using System.Globalization;
using System.Numerics;

namespace Super.Testing.Activities;

/// <summary>Which values of two cells count as equal.</summary>
internal sealed class CellRules
{
    internal decimal NumericTolerance { get; init; }
    internal TimeSpan DateTolerance { get; init; }
    internal bool IgnoreCase { get; init; }
    internal bool TrimText { get; init; }
    internal bool EmptyEqualsNull { get; init; }
    internal bool ConvertText { get; init; }
}

// Tables from a file, a database and a worksheet store the same value with different CLR types. Equal numbers get one
// form and every date is a DateTime, so that equality is the same for cells and for the hash of a key.
// A whole number counts with its exact value and a fraction with its shortest text: the Double 0.1 is the Decimal 0.1.
internal sealed class CellComparer(CellRules rules) : IEqualityComparer<object?>
{
    private static readonly string[] Dates =
        ["yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK"];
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
            (decimal a, decimal b) => a == b || Within(a, b),
            (decimal or double or BigInteger, decimal or double or BigInteger) => left.Equals(right) || Near(ToDouble(left), ToDouble(right)),
            (DateTime a, DateTime b) => (a - b).Duration() <= rules.DateTolerance,
            (DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() <= rules.DateTolerance,
            _ => ((IEqualityComparer<object?>)this).Equals(left, right)
        };
    }

    private bool Near(double a, double b) =>
        rules.NumericTolerance > 0 && Math.Abs(a - b) <= (double)rules.NumericTolerance;

    private static double ToDouble(object number) =>
        number is BigInteger whole ? (double)whole : System.Convert.ToDouble(number, CultureInfo.InvariantCulture);

    // Two numbers near opposite ends of the range have no decimal difference.
    private bool Within(decimal a, decimal b)
    {
        if (rules.NumericTolerance == 0) return false;
        try { return Math.Abs(a - b) <= rules.NumericTolerance; }
        catch (OverflowException) { return false; }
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
            case BigInteger number: return Whole(number);
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                return System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            case DateOnly date: return date.ToDateTime(TimeOnly.MinValue);
        }
        if (value is not string text) return value;
        if (rules.TrimText) text = text.Trim();
        return text.Length == 0 && rules.EmptyEqualsNull ? null : text;
    }

    // A decimal if it holds the number. No decimal equals one of the others: a very large whole number, a very small
    // fraction, infinity and NaN.
    private static object Number(double value)
    {
        if (!double.IsFinite(value)) return value;
        if (Math.Truncate(value) == value) return Whole(new BigInteger(value));
        // A cast would round the value to 15 digits.
        var number = decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        return double.Parse(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) == value ? number : value;
    }

    // The nearest double of 1.1F is 1.10000002384186. Its text is 1.1.
    private static object Number(float value) => Number(float.IsFinite(value) && MathF.Truncate(value) != value
        ? double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : value);

    private static object Whole(BigInteger value) =>
        BigInteger.Abs(value) <= new BigInteger(decimal.MaxValue) ? (decimal)value : value;

    /// <summary>Reads text as the kind of the other value. Uses the invariant culture and ISO 8601 dates only.</summary>
    internal static object? Convert(object? value, object? other) => (value, other) switch
    {
        (string text, decimal or double or BigInteger) when ReadNumber(text) is { } number => number,
        (string text, DateTime) when DateTime.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var date) => date,
        (string text, DateTimeOffset) when DateTimeOffset.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) => date,
        _ => value
    };

    private static object? ReadNumber(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var wide) || !double.IsFinite(wide)) return null;
        var number = Number(wide);
        // A decimal has more digits, but it reads 1E-30 as zero.
        return number is not double && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : number;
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
