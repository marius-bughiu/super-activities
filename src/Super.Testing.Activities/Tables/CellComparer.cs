using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Super.Testing.Activities;

/// <summary>Which values of two cells count as equal.</summary>
internal sealed class CellRules
{
    internal double NumericTolerance { get; init; }
    internal TimeSpan DateTolerance { get; init; }
    internal bool IgnoreCase { get; init; }
    internal bool TrimText { get; init; }
    internal bool EmptyEqualsNull { get; init; }
    internal bool ConvertText { get; init; }
}

/// <summary>The value of a finite number: whole digits times a power of ten. Equal numbers have one form, without zeros at the end.</summary>
internal readonly record struct ExactNumber(BigInteger Digits, int Power)
{
    /// <summary>Reads a number as .NET writes it for the invariant culture, with all its digits.</summary>
    internal static ExactNumber Read(string text)
    {
        int end = text.IndexOfAny(['E', 'e']), power = 0;
        if (end >= 0) (text, power) = (text[..end], int.Parse(text[(end + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        int point = text.IndexOf('.');
        if (point >= 0) (text, power) = (text.Remove(point, 1), power - (text.Length - point - 1));
        string digits = text.TrimEnd('0');
        return digits is "" or "-" or "+" ? default
            : new(BigInteger.Parse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), power + text.Length - digits.Length);
    }

    /// <summary>Whether the exact difference is not larger than the limit.</summary>
    internal bool IsWithin(ExactNumber limit, ExactNumber other)
    {
        int power = Math.Min(Power, Math.Min(limit.Power, other.Power));
        BigInteger Scaled(ExactNumber number) => number.Digits * BigInteger.Pow(10, number.Power - power);
        return BigInteger.Abs(Scaled(this) - Scaled(other)) <= Scaled(limit);
    }
}

// Tables from a file, a database and a worksheet store the same value with different CLR types. Equal numbers get one
// form and every date is a DateTime, so that equality is the same for cells and for the hash of a key.
// A whole number counts with its exact value and a fraction with its shortest text: the Double 0.1 is the Decimal 0.1.
internal sealed class CellComparer(CellRules rules) : IEqualityComparer<object?>
{
    private static readonly string[] Dates =
        ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK"];
    private static readonly Regex NumberText = new(@"\A[\t-\r ]*[+-]?([0-9]+\.?[0-9]*|\.[0-9]+)([Ee][+-]?[0-9]+)?[\t-\r ]*\z", RegexOptions.CultureInvariant);
    // A tolerance follows the same rule as a cell.
    private readonly object _tolerance = Number(rules.NumericTolerance);
    private readonly StringComparer _text = rules.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal bool AreEqual(object? expected, object? actual)
    {
        var (left, right) = (Normalize(expected), Normalize(actual));
        if (rules.ConvertText)
        {
            left = Convert(left, right);
            right = Convert(right, left);
        }
        return (left, right) switch
        {
            (ExactNumber a, ExactNumber b) => a == b || rules.NumericTolerance > 0 && _tolerance is ExactNumber limit && a.IsWithin(limit, b),
            (DateTime a, DateTime b) => (a - b).Duration() <= rules.DateTolerance,
            (DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() <= rules.DateTolerance,
            _ => ((IEqualityComparer<object?>)this).Equals(left, right)
        };
    }

    /// <summary>One form for equal values. Tolerances cannot apply here.</summary>
    internal object? Normalize(object? value)
    {
        switch (value)
        {
            case null or DBNull: return null;
            case char letter: value = letter.ToString(); break;
            case float number: return Number(number);
            case double number: return Number(number);
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal or BigInteger:
                return ExactNumber.Read(System.Convert.ToString(value, CultureInfo.InvariantCulture)!);
            case DateOnly date: return date.ToDateTime(TimeOnly.MinValue);
        }
        if (value is not string text) return value;
        if (rules.TrimText) text = text.Trim();
        return text.Length == 0 && rules.EmptyEqualsNull ? null : text;
    }

    // Infinity and NaN stay as they are.
    private static object Number(double value) => !double.IsFinite(value) ? value
        : ExactNumber.Read(Math.Truncate(value) == value ? new BigInteger(value).ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture));

    // The nearest double of 1.1F is 1.10000002384186. Its text is 1.1.
    private static object Number(float value) => float.IsFinite(value) && MathF.Truncate(value) != value
        ? ExactNumber.Read(value.ToString(CultureInfo.InvariantCulture)) : Number((double)value);

    /// <summary>Reads text as the kind of the other value. Uses the invariant culture and ISO 8601 dates only.</summary>
    internal static object? Convert(object? value, object? other) => (value, other) switch
    {
        (string text, ExactNumber or double) when ReadNumber(text) is { } number => number,
        (string text, DateTime) when DateTime.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var date) => date,
        (string text, DateTimeOffset) when DateTimeOffset.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) => date,
        _ => value
    };

    private static object? ReadNumber(string text)
    {
        if (!NumberText.IsMatch(text)) return null;
        if (text.IndexOfAny(['E', 'e']) < 0) return ExactNumber.Read(text.Trim());
        double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value)) return null;
        // A number that is too small for a Double is not zero.
        if (value == 0) return text.Split('E', 'e')[0].IndexOfAny("123456789".ToCharArray()) < 0 ? default(ExactNumber) : null;
        // The text of a Double has up to 17 digits, and other digits than the exact value of 1E+30. Where no decimal can
        // hold the number, such text means the Double.
        var exact = ExactNumber.Read(text.Trim());
        bool isDecimal = Math.Abs(value) < (double)decimal.MaxValue && exact.Power >= -28;
        return isDecimal || BigInteger.Abs(exact.Digits) >= 100_000_000_000_000_000 ? exact : Number(value);
    }

    bool IEqualityComparer<object?>.Equals(object? a, object? b) => (a, b) switch
    {
        (string x, string y) => _text.Equals(x, y),
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        _ => Equals(a, b)
    };

    int IEqualityComparer<object?>.GetHashCode(object? value) => value switch
    {
        null => 0,
        string text => _text.GetHashCode(text),
        byte[] bytes => Hash(bytes),
        _ => value.GetHashCode()
    };

    // Binary keys such as a row version all have the same length.
    private static int Hash(byte[] bytes)
    {
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }

    /// <summary>Text of a value for the row key. The same on every machine.</summary>
    internal static string Format(object? value) => value switch
    {
        null or DBNull => "(null)",
        DateTime date => date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        byte[] bytes => "0x" + System.Convert.ToHexString(bytes),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
