using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Super.Data.Activities;

/// <summary>
/// A value as Parquet and Avro store it. Numbers, dates and times are in Bits. Text, binary and UUID are in Bytes.
/// A decimal is the big-endian two's complement of its unscaled value.
/// </summary>
internal readonly record struct Cell(long Bits, byte[] Bytes)
{
    private const long UnixTicks = 621355968000000000;
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Converts a value of a table. A value that does not fit without a loss throws a FormatException.</summary>
    internal static Cell From(object value, ColumnType type)
    {
        // Text columns become typed columns when the user names a type.
        if (value is string source && type.Kind is not (ColumnKind.String or ColumnKind.Char or ColumnKind.Json))
            value = TextValue.Parse(source, type, null);
        return type.Kind switch
        {
            ColumnKind.Boolean => value is bool flag ? Number(flag ? 1 : 0) : throw Wrong(value, type),
            ColumnKind.Int8 => Integer(value, type, sbyte.MinValue, sbyte.MaxValue),
            ColumnKind.Int16 => Integer(value, type, short.MinValue, short.MaxValue),
            ColumnKind.Int32 => Integer(value, type, int.MinValue, int.MaxValue),
            ColumnKind.Int64 => Integer(value, type, long.MinValue, long.MaxValue),
            ColumnKind.UInt8 => Integer(value, type, 0, byte.MaxValue),
            ColumnKind.UInt16 => Integer(value, type, 0, ushort.MaxValue),
            ColumnKind.UInt32 => Integer(value, type, 0, uint.MaxValue),
            ColumnKind.UInt64 => Integer(value, type, 0, ulong.MaxValue),
            ColumnKind.Float => Number(BitConverter.SingleToInt32Bits(ToFloat(value, type))),
            ColumnKind.Double => Number(BitConverter.DoubleToInt64Bits(ToDouble(value, type))),
            ColumnKind.Decimal => new(0, ToUnscaled(value, type)),
            ColumnKind.String or ColumnKind.Json => Text(value as string ?? TextValue.Format(value)),
            ColumnKind.Char => value is char or string { Length: 1 } ? Text(value.ToString()!) : throw Wrong(value, type),
            ColumnKind.Binary => new(0, value as byte[] ?? throw Wrong(value, type)),
            ColumnKind.Uuid => new(0, value is Guid id ? FromGuid(id) : throw Wrong(value, type)),
            ColumnKind.Date => Number(ToDays(value, type)),
            ColumnKind.Time => Number(Units(value switch
            {
                TimeOnly time => time.Ticks,
                TimeSpan time when time >= TimeSpan.Zero && time < TimeSpan.FromDays(1) => time.Ticks,
                _ => throw Wrong(value, type)
            }, type)),
            // The clock time. A table column has no time zone.
            ColumnKind.Timestamp => Number(Units((value is DateTime time ? time.Ticks : throw Wrong(value, type)) - UnixTicks, type)),
            ColumnKind.TimestampUtc or ColumnKind.UtcDateTime => Number(Units(value switch
            {
                DateTimeOffset time => time.UtcTicks,
                DateTime { Kind: not DateTimeKind.Unspecified } time => time.ToUniversalTime().Ticks,
                DateTime => throw new FormatException("is a DateTime without a time zone. Use a DateTimeOffset column, a column with DateTimeMode Utc or the type timestamp"),
                _ => throw Wrong(value, type)
            } - UnixTicks, type)),
            ColumnKind.Duration => Number(value is TimeSpan span ? span.Ticks : throw Wrong(value, type)),
            _ => throw Wrong(value, type)
        };
    }

    /// <summary>Converts a stored value to the .NET type of its column. A value that does not fit throws a FormatException.</summary>
    internal static object ToObject(long bits, ReadOnlySpan<byte> bytes, ColumnType type) => type.Kind switch
    {
        ColumnKind.Boolean => bits != 0,
        ColumnKind.Int8 => checked((sbyte)bits),
        ColumnKind.Int16 => checked((short)bits),
        ColumnKind.Int32 => checked((int)bits),
        ColumnKind.Int64 => bits,
        ColumnKind.UInt8 => checked((byte)bits),
        ColumnKind.UInt16 => checked((ushort)bits),
        ColumnKind.UInt32 => checked((uint)bits),
        ColumnKind.UInt64 => unchecked((ulong)bits),
        ColumnKind.Float => BitConverter.Int32BitsToSingle(unchecked((int)bits)),
        ColumnKind.Double => BitConverter.Int64BitsToDouble(bits),
        ColumnKind.Decimal => ToDecimal(bytes, type.Scale),
        ColumnKind.Char => ToText(bytes) is { Length: 1 } text ? text[0] : throw new FormatException("is not one character"),
        ColumnKind.Binary => bytes.ToArray(),
        ColumnKind.Uuid => ToGuid(bytes),
        ColumnKind.Date => IsDate(bits) ? DateOnly.FromDayNumber((int)bits + 719162) : throw Range("a date"),
        ColumnKind.Time => bits >= 0 && bits < type.UnitsPerDay ? new TimeOnly(Ticks(bits, type)) : throw Range("a time of day"),
        ColumnKind.Timestamp => ToDateTime(bits, type, DateTimeKind.Unspecified),
        ColumnKind.UtcDateTime => ToDateTime(bits, type, DateTimeKind.Utc),
        ColumnKind.TimestampUtc => new DateTimeOffset(ToDateTime(bits, type, DateTimeKind.Utc)),
        ColumnKind.Duration => TimeSpan.FromTicks(bits),
        _ => ToText(bytes)
    };

    internal static string ToText(ReadOnlySpan<byte> bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw new FormatException("is not valid UTF-8 text"); }
    }

    /// <summary>Tells if a number of days since 1970 is in the years 1 to 9999, which .NET knows.</summary>
    internal static bool IsDate(long days) => days is >= -719162 and <= 2932896;

    private static Cell Number(long bits) => new(bits, []);

    private static Cell Text(string text)
    {
        try { return new(0, Utf8.GetBytes(text)); }
        catch (EncoderFallbackException) { throw new FormatException("is not valid Unicode text"); }
    }

    private static Cell Integer(object value, ColumnType type, BigInteger least, BigInteger most)
    {
        BigInteger number = value switch
        {
            sbyte or short or int or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            byte or ushort or uint or ulong => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
            BigInteger big => big,
            decimal exact when decimal.Truncate(exact) == exact => new(exact),
            // Excel ranges hold whole numbers as doubles.
            double or float when Convert.ToDouble(value, CultureInfo.InvariantCulture) is var real && Math.Truncate(real) == real && double.IsFinite(real) => new(real),
            double or float or decimal => throw new FormatException($"has a fraction that {type} cannot keep"),
            _ => throw Wrong(value, type)
        };
        if (number < least || number > most) throw Range(type.ToString());
        return Number(number > long.MaxValue ? unchecked((long)(ulong)number) : (long)number);
    }

    private static double ToDouble(object value, ColumnType type)
    {
        switch (value)
        {
            case double real: return real;
            case float real: return real;
            case decimal or sbyte or short or int or long or byte or ushort or uint or ulong or BigInteger:
                // Convert.ToDouble does not always find the nearest double of a decimal.
                string digits = TextValue.Format(value);
                double result = double.Parse(digits, CultureInfo.InvariantCulture);
                if (ExactNumber.Same(result.ToString("R", CultureInfo.InvariantCulture), digits)) return result;
                throw new FormatException($"has more digits than {type} can keep");
            default: throw Wrong(value, type);
        }
    }

    private static float ToFloat(object value, ColumnType type)
    {
        if (value is float real) return real;
        double number = ToDouble(value, type);
        float result = (float)number;
        // 0.1 has another nearest double than its nearest float, but both show the same digits.
        if (double.IsNaN(number) || result == number || float.IsFinite(result) && ExactNumber.Same(
                result.ToString("R", CultureInfo.InvariantCulture), number.ToString("R", CultureInfo.InvariantCulture))) return result;
        throw new FormatException($"has more digits than {type} can keep");
    }

    private static byte[] ToUnscaled(object value, ColumnType type)
    {
        BigInteger unscaled;
        int scale = 0;
        switch (value)
        {
            case sbyte or short or int or long or byte or ushort or uint or ulong or BigInteger:
                unscaled = value is BigInteger big ? big : value is ulong large ? large : Convert.ToInt64(value, CultureInfo.InvariantCulture);
                break;
            case decimal or double or float:
                if (value is decimal exact) (unscaled, scale) = Split(exact);
                else
                {
                    double real = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    if (!double.IsFinite(real)) throw Range(type.ToString());
                    (unscaled, scale) = ExactNumber.Split(((IFormattable)value).ToString("R", CultureInfo.InvariantCulture));
                }
                break;
            // From text, with up to 1000 digits.
            case ValueTuple<BigInteger, int> parsed: (unscaled, scale) = parsed; break;
            default: throw Wrong(value, type);
        }
        for (; scale > type.Scale; scale--)
        {
            unscaled = BigInteger.DivRem(unscaled, 10, out var rest);
            if (!rest.IsZero) throw new FormatException($"has more decimal places than {type} can keep");
        }
        unscaled *= BigInteger.Pow(10, type.Scale - scale);
        if (BigInteger.Abs(unscaled) >= BigInteger.Pow(10, type.Precision)) throw Range(type.ToString());
        return unscaled.ToByteArray(isBigEndian: true);
    }

    internal static (BigInteger Unscaled, int Scale) Split(decimal value)
    {
        var parts = decimal.GetBits(value);
        BigInteger number = (new BigInteger((uint)parts[2]) << 64) + (new BigInteger((uint)parts[1]) << 32) + (uint)parts[0];
        return (parts[3] < 0 ? -number : number, parts[3] >> 16 & 0xFF);
    }

    internal static BigInteger Unscaled(ReadOnlySpan<byte> bytes) =>
        bytes.Length <= 64 ? new(bytes, isBigEndian: true) : throw Range("a decimal");

    private static decimal ToDecimal(ReadOnlySpan<byte> bytes, int scale)
    {
        var number = Unscaled(bytes);
        var size = BigInteger.Abs(number);
        // decimal has 96 bits and 28 decimal places. Zeros at the end do not count.
        while ((scale > 28 || size.GetBitLength() > 96) && scale > 0)
        {
            var shorter = BigInteger.DivRem(size, 10, out var rest);
            if (!rest.IsZero) break;
            (size, scale) = (shorter, scale - 1);
        }
        if (scale > 28 && size.IsZero) scale = 28;
        if (scale > 28 || size.GetBitLength() > 96) throw Range("a .NET decimal, which has 28 to 29 digits");
        Span<byte> parts = stackalloc byte[12];
        size.TryWriteBytes(parts, out int _, isUnsigned: true);
        return new(BinaryPrimitives.ReadInt32LittleEndian(parts), BinaryPrimitives.ReadInt32LittleEndian(parts[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(parts[8..]), number.Sign < 0, (byte)scale);
    }

    private static int ToDays(object value, ColumnType type) => value switch
    {
        DateOnly date => date.DayNumber - 719162,
        DateTime time when time.TimeOfDay == TimeSpan.Zero => (int)((time.Ticks - UnixTicks) / TimeSpan.TicksPerDay),
        DateTime => throw new FormatException("has a time of day that date cannot keep"),
        _ => throw Wrong(value, type)
    };

    // One tick is 100 ns.
    private static long Units(long ticks, ColumnType type)
    {
        long divisor = type.Unit switch { TimeUnit.Milliseconds => 10_000, TimeUnit.Microseconds => 10, _ => 1 };
        if (ticks % divisor != 0) throw new FormatException($"has a more precise time than {type} can keep");
        if (type.Unit != TimeUnit.Nanoseconds) return ticks / divisor;
        return ticks is >= long.MinValue / 100 and <= long.MaxValue / 100 ? ticks * 100
            : throw new FormatException($"is outside the range of {type}, the years 1677 to 2262");
    }

    private static long Ticks(long units, ColumnType type)
    {
        if (type.Unit != TimeUnit.Nanoseconds) return checked(units * (type.Unit == TimeUnit.Milliseconds ? 10_000 : 10));
        return units % 100 == 0 ? units / 100 : throw new FormatException("has nanoseconds that .NET cannot keep. Its smallest step is 100 ns");
    }

    private static DateTime ToDateTime(long units, ColumnType type, DateTimeKind kind)
    {
        var (days, rest) = SplitDays(units, type);
        return ToDateTime(days, rest, type, kind);
    }

    /// <summary>Converts days since 1970 and the units of that day.</summary>
    internal static DateTime ToDateTime(long days, long rest, ColumnType type, DateTimeKind kind) =>
        IsDate(days) ? new(days * TimeSpan.TicksPerDay + UnixTicks + Ticks(rest, type), kind) : throw Range("a DateTime, the years 1 to 9999");

    /// <summary>Days and the units of the last day, which are never negative.</summary>
    internal static (long Days, long Units) SplitDays(long units, ColumnType type)
    {
        long days = Math.DivRem(units, type.UnitsPerDay, out long rest);
        return rest < 0 ? (days - 1, rest + type.UnitsPerDay) : (days, rest);
    }

    // Both formats store the bytes in the order of the text. .NET swaps the first three groups.
    private static byte[] FromGuid(Guid id) => Convert.FromHexString(id.ToString("N"));

    private static Guid ToGuid(ReadOnlySpan<byte> bytes) =>
        bytes.Length == 16 ? Guid.ParseExact(Convert.ToHexString(bytes), "N") : throw new FormatException("is not a UUID of 16 bytes");

    private static FormatException Range(string type) => new($"is outside the range of {type}");
    private static FormatException Wrong(object value, ColumnType type) => new($"is a {value.GetType().Name}, which does not convert to {type}");
}
