using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Super.Data.Activities;

/// <summary>Text form of values in CSV files, text columns and nested JSON. Reading it back gives the same value.</summary>
internal static class TextValue
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex Iso = new(@"\A(\d{4}-\d\d-\d\d)(?:[T ](\d\d:\d\d(?::\d\d(?:\.\d{1,9})?)?)\s?(Z|[+-]\d\d:\d\d)?)?\z", RegexOptions.CultureInvariant);
    private static readonly Regex Plain = new(@"\A[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]{1,4})?\z");

    internal static string Format(object value) => value switch
    {
        string text => text,
        bool flag => flag ? "true" : "false",
        double or float => ((IFormattable)value).ToString("R", Invariant),
        DateTime time => time.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", Invariant),
        DateTimeOffset { Offset.Ticks: 0 } time => time.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", Invariant),
        DateTimeOffset time => time.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", Invariant),
        DateOnly date => date.ToString("yyyy-MM-dd", Invariant),
        TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", Invariant),
        TimeSpan span => span.ToString("c", Invariant),
        byte[] bytes => Convert.ToBase64String(bytes),
        JToken token => token.ToString(Newtonsoft.Json.Formatting.None, []),
        char or Guid or Enum or decimal or BigInteger or IConvertible => Convert.ToString(value, Invariant)!,
        _ => throw new FormatException($"is a {value.GetType().Name}, which has no text form here. Convert it to JSON text first")
    };

    /// <summary>Exact text of a stored value, also of one that .NET has no type for.</summary>
    internal static string Format(long bits, ReadOnlySpan<byte> bytes, ColumnType type)
    {
        if (type.Kind == ColumnKind.Decimal)
        {
            var number = Cell.Unscaled(bytes);
            string digits = BigInteger.Abs(number).ToString(Invariant).PadLeft(type.Scale + 1, '0');
            if (type.Scale > 0) digits = digits.Insert(digits.Length - type.Scale, ".");
            return number.Sign < 0 ? "-" + digits : digits;
        }
        // Some databases store infinity as the largest number. Keep it instead of inventing a date.
        if (type.Kind == ColumnKind.Date && !Cell.IsDate(bits) || type.Kind == ColumnKind.Time && (bits < 0 || bits >= type.UnitsPerDay)) return bits.ToString(Invariant);
        if (!type.HasUnit) return Format(Cell.ToObject(bits, bytes, type));
        var (days, rest) = Cell.SplitDays(bits, type);
        return FormatTime(days, rest, type);
    }

    /// <summary>Exact text of days since 1970 and the units of that day.</summary>
    internal static string FormatTime(long days, long rest, ColumnType type)
    {
        if (!Cell.IsDate(days)) return (new BigInteger(days) * type.UnitsPerDay + rest).ToString(Invariant);
        long perSecond = type.UnitsPerDay / 86400;
        string fraction = (rest % perSecond).ToString(Invariant).PadLeft(perSecond.ToString(Invariant).Length - 1, '0').TrimEnd('0');
        string time = new TimeOnly(rest / perSecond * TimeSpan.TicksPerSecond).ToString("HH:mm:ss", Invariant) + (fraction.Length > 0 ? "." + fraction : "");
        return type.Kind == ColumnKind.Time ? time : DateOnly.FromDayNumber((int)days + 719162).ToString("yyyy-MM-dd", Invariant) + "T" + time + (type.Kind == ColumnKind.Timestamp ? "" : "Z");
    }

    /// <summary>
    /// Reads text for a typed column. Without a culture a number has a decimal point and no thousands separator,
    /// and a date is ISO 8601. A text that is not clearly of the type throws a FormatException.
    /// </summary>
    internal static object Parse(string text, ColumnType type, CultureInfo? culture)
    {
        text = text.Trim();
        switch (type.Kind)
        {
            case ColumnKind.Boolean:
                return text.ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => throw Fail(type) };
            case ColumnKind.Float or ColumnKind.Double:
                if (text is "NaN" or "Infinity" or "-Infinity") return type.Kind == ColumnKind.Float ? (object)float.Parse(text, Invariant) : double.Parse(text, Invariant);
                string real = Number(text, type, culture);
                object result = type.Kind == ColumnKind.Float ? (object)float.Parse(real, Invariant) : double.Parse(real, Invariant);
                bool finite = double.IsFinite(Convert.ToDouble(result, Invariant));
                return finite && ExactNumber.Same(Format(result), real) ? result : throw new FormatException($"has more digits than {type} can keep");
            case ColumnKind.Decimal:
                return ExactNumber.Split(Number(text, type, culture));
            case >= ColumnKind.Int8 and <= ColumnKind.UInt64:
                var (number, scale) = ExactNumber.Split(Number(text, type, culture));
                return scale == 0 ? number : throw new FormatException($"has a fraction that {type} cannot keep");
            case ColumnKind.Uuid:
                return Guid.TryParse(text, out var id) ? id : throw Fail(type);
            case ColumnKind.Binary:
                try { return Convert.FromBase64String(text); }
                catch (FormatException) { throw Fail(type); }
            case ColumnKind.Duration:
                return TimeSpan.TryParseExact(text, "c", Invariant, out var span) ? span : throw Fail(type);
            case ColumnKind.Time:
                return TimeOnly.TryParseExact(Fraction(text), ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"], Invariant, DateTimeStyles.None, out var time) ? time : throw Fail(type);
            case ColumnKind.Date or ColumnKind.Timestamp or ColumnKind.TimestampUtc or ColumnKind.UtcDateTime:
                return Date(text, type, culture);
            default:
                return text;
        }
    }

    // Returns a number in the invariant form.
    private static string Number(string text, ColumnType type, CultureInfo? culture)
    {
        if (culture is not null)
        {
            var format = culture.NumberFormat;
            string point = Regex.Escape(format.NumberDecimalSeparator), group = format.NumberGroupSeparator;
            // Some cultures use a kind of space that files rarely contain.
            string separator = string.IsNullOrWhiteSpace(group) ? @"[\s\u00A0\u202F]" : Regex.Escape(group);
            // .NET reads the German text 1.5 as 15. Accept only complete groups of three digits.
            var match = Regex.Match(text, $@"\A([+-]?)([0-9]+|[0-9]{{1,3}}(?:{separator}[0-9]{{3}})+)(?:{point}([0-9]+))?\z");
            if (!match.Success) throw Fail(type);
            string whole = Regex.Replace(match.Groups[2].Value, "[^0-9]", "");
            return match.Groups[1].Value + whole + (match.Groups[3].Success ? "." + match.Groups[3].Value : "");
        }
        if (!Plain.IsMatch(text)) throw Fail(type);
        // BigInteger does not accept a plus sign with nothing behind it, or an empty whole part.
        return text.StartsWith('.') ? "0" + text : text;
    }

    private static object Date(string text, ColumnType type, CultureInfo? culture)
    {
        var match = Iso.Match(text);
        if (!match.Success)
        {
            if (culture is null || type.Kind is ColumnKind.TimestampUtc or ColumnKind.UtcDateTime ||
                !CultureDate.TryParse(text, culture, out var local)) throw Fail(type);
            return local;
        }
        bool zoned = match.Groups[3].Success;
        bool wantsZone = type.Kind is ColumnKind.TimestampUtc or ColumnKind.UtcDateTime;
        if (zoned && !wantsZone) throw new FormatException($"has a time zone that {type} cannot keep");
        if (!zoned && wantsZone) throw new FormatException("needs Z or an offset such as +02:00");
        string clock = match.Groups[2].Success ? match.Groups[2].Value : "00:00";
        string normal = $"{match.Groups[1].Value}T{(clock.Length == 5 ? clock + ":00" : Fraction(clock))}";
        const string pattern = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF";
        if (zoned) return DateTimeOffset.TryParseExact(normal + match.Groups[3].Value, pattern + "K", Invariant, DateTimeStyles.None, out var moment) ? moment : throw Fail(type);
        return DateTime.TryParseExact(normal, pattern, Invariant, DateTimeStyles.None, out var value) ? value : throw Fail(type);
    }

    // .NET keeps seven digits of a second.
    private static string Fraction(string time)
    {
        int point = time.IndexOf('.');
        if (point < 0 || time.Length - point - 1 <= 7) return time;
        return time[(point + 8)..].Trim('0').Length == 0 ? time[..(point + 8)] : throw new FormatException("has nanoseconds that .NET cannot keep. Its smallest step is 100 ns");
    }

    private static FormatException Fail(ColumnType type) => new($"is not a valid {type}");
}
