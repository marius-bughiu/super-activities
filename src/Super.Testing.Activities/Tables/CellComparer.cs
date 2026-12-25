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

// Tables from a file, a database and a worksheet store the same value with different CLR types. Every number becomes
// a decimal and every date a DateTime, so that equality is the same for cells and for the hash of a key.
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
            (double a, double b) => a.Equals(b) || Near(a, b),
            (decimal or double, decimal or double) => Near(System.Convert.ToDouble(left), System.Convert.ToDouble(right)),
            (DateTime a, DateTime b) => (a - b).Duration() <= rules.DateTolerance,
            (DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() <= rules.DateTolerance,
            _ => ((IEqualityComparer<object?>)this).Equals(left, right)
        };
    }

    private bool Near(double a, double b) =>
        rules.NumericTolerance > 0 && Math.Abs(a - b) <= (double)rules.NumericTolerance;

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
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                return System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            case DateOnly date: return date.ToDateTime(TimeOnly.MinValue);
        }
        if (value is not string text) return value;
        if (rules.TrimText) text = text.Trim();
        return text.Length == 0 && rules.EmptyEqualsNull ? null : text;
    }

    // A decimal holds every whole number of a double, and 15 digits of a fraction. The rest of the range stays a double.
    private static object Number(double value)
    {
        if (value == 0) return 0m;
        double size = Math.Abs(value);
        if (size is < 1e-12 or >= 7e27 or double.NaN) return value;
        return Math.Truncate(value) == value ? (decimal)new BigInteger(value) : (decimal)value;
    }

    private static object Number(float value) =>
        // The decimal of a float has its 7 digits. The double of 1.1F is 1.10000002384186.
        Math.Abs(value) is >= 1e-12F and < 7e27F && MathF.Truncate(value) != value ? (decimal)value : Number((double)value);

    /// <summary>Reads text as the kind of the other value. Uses the invariant culture and ISO 8601 dates only.</summary>
    internal static object? Convert(object? value, object? other) => (value, other) switch
    {
        (string text, decimal or double) when ReadNumber(text) is { } number => number,
        (string text, DateTime) when DateTime.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var date) => date,
        (string text, DateTimeOffset) when DateTimeOffset.TryParseExact(text.Trim(), Dates, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) => date,
        _ => value
    };

    private static object? ReadNumber(string text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var wide) && double.IsFinite(wide) ? Number(wide)
        : null;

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
