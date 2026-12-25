using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.Data.Activities;

internal enum ColumnKind
{
    Boolean, Int8, Int16, Int32, Int64, UInt8, UInt16, UInt32, UInt64, Float, Double, Decimal, String, Char, Binary, Uuid,
    Date, Time, Timestamp, TimestampUtc, UtcDateTime, Duration, Json
}

internal enum TimeUnit { Milliseconds, Microseconds, Nanoseconds }

/// <summary>Type of a column in the terms that users write and read, such as decimal(18,2) or timestamp(us).</summary>
internal sealed record ColumnType(ColumnKind Kind, TimeUnit Unit = TimeUnit.Microseconds, int Precision = 0, int Scale = 0)
{
    internal const int MaxPrecision = 38;

    private static readonly Dictionary<string, ColumnKind> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["boolean"] = ColumnKind.Boolean, ["int8"] = ColumnKind.Int8, ["int16"] = ColumnKind.Int16, ["int32"] = ColumnKind.Int32,
        ["int64"] = ColumnKind.Int64, ["uint8"] = ColumnKind.UInt8, ["uint16"] = ColumnKind.UInt16, ["uint32"] = ColumnKind.UInt32,
        ["uint64"] = ColumnKind.UInt64, ["float"] = ColumnKind.Float, ["double"] = ColumnKind.Double, ["decimal"] = ColumnKind.Decimal,
        ["string"] = ColumnKind.String, ["char"] = ColumnKind.Char, ["binary"] = ColumnKind.Binary, ["uuid"] = ColumnKind.Uuid,
        ["date"] = ColumnKind.Date, ["time"] = ColumnKind.Time, ["timestamp"] = ColumnKind.Timestamp,
        ["timestamp_utc"] = ColumnKind.TimestampUtc, ["datetime_utc"] = ColumnKind.UtcDateTime, ["duration"] = ColumnKind.Duration,
        ["json"] = ColumnKind.Json
    };

    /// <summary>Type of the DataTable column that holds the values.</summary>
    internal Type ClrType => Kind switch
    {
        ColumnKind.Boolean => typeof(bool),
        ColumnKind.Int8 => typeof(sbyte),
        ColumnKind.Int16 => typeof(short),
        ColumnKind.Int32 => typeof(int),
        ColumnKind.Int64 => typeof(long),
        ColumnKind.UInt8 => typeof(byte),
        ColumnKind.UInt16 => typeof(ushort),
        ColumnKind.UInt32 => typeof(uint),
        ColumnKind.UInt64 => typeof(ulong),
        ColumnKind.Float => typeof(float),
        ColumnKind.Double => typeof(double),
        ColumnKind.Decimal => typeof(decimal),
        ColumnKind.Char => typeof(char),
        ColumnKind.Binary => typeof(byte[]),
        ColumnKind.Uuid => typeof(Guid),
        ColumnKind.Date => typeof(DateOnly),
        ColumnKind.Time => typeof(TimeOnly),
        ColumnKind.Timestamp or ColumnKind.UtcDateTime => typeof(DateTime),
        ColumnKind.TimestampUtc => typeof(DateTimeOffset),
        ColumnKind.Duration => typeof(TimeSpan),
        _ => typeof(string)
    };

    internal bool HasUnit => Kind is ColumnKind.Time or ColumnKind.Timestamp or ColumnKind.TimestampUtc or ColumnKind.UtcDateTime;

    internal long UnitsPerDay => Unit switch
    {
        TimeUnit.Milliseconds => 86_400_000L,
        TimeUnit.Microseconds => 86_400_000_000L,
        _ => 86_400_000_000_000L
    };

    /// <summary>Reads a type name. Times default to microseconds and decimal needs its precision and scale.</summary>
    internal static ColumnType Parse(string? text, string column)
    {
        var match = Regex.Match(text ?? "", @"\A\s*(\w+)\s*(?:\(\s*(\w+)\s*(?:,\s*(\d{1,2})\s*)?\))?\s*\z", RegexOptions.CultureInvariant);
        if (match.Success && Names.TryGetValue(match.Groups[1].Value, out var kind))
        {
            var type = new ColumnType(kind);
            var (first, second) = (match.Groups[2], match.Groups[3]);
            if (kind == ColumnKind.Decimal && second.Success && first.Value.Length <= 2 && int.TryParse(first.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int precision))
            {
                int scale = int.Parse(second.Value, CultureInfo.InvariantCulture);
                if (precision is >= 1 and <= MaxPrecision && scale <= precision) return type with { Precision = precision, Scale = scale };
            }
            else if (type.HasUnit && !second.Success)
            {
                TimeUnit? unit = first.Value.ToLowerInvariant() switch
                {
                    "" or "us" => TimeUnit.Microseconds,
                    "ms" => TimeUnit.Milliseconds,
                    "ns" => TimeUnit.Nanoseconds,
                    _ => null
                };
                if (unit is { } known) return type with { Unit = known };
            }
            else if (kind != ColumnKind.Decimal && !first.Success) return type;
        }
        throw new ArgumentException($"The type of column '{column}' is not known. Use a name such as string, int64, double, " +
            $"decimal(18,2), date, timestamp(us) or timestamp_utc(us). The precision of a decimal is at most {MaxPrecision}.");
    }

    /// <summary>Name that <see cref="Parse"/> accepts.</summary>
    public override string ToString()
    {
        string name = Names.First(one => one.Value == Kind).Key;
        if (Kind == ColumnKind.Decimal) return string.Create(CultureInfo.InvariantCulture, $"{name}({Precision},{Scale})");
        return HasUnit ? $"{name}({(Unit switch { TimeUnit.Milliseconds => "ms", TimeUnit.Microseconds => "us", _ => "ns" })})" : name;
    }
}

/// <summary>One column of a table or file.</summary>
internal sealed record DataField(string Name, ColumnType Type, bool Nullable);
