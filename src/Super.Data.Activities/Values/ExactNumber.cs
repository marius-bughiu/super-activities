using System.Globalization;
using System.Numerics;

namespace Super.Data.Activities;

/// <summary>Compares decimal texts by value, so that a conversion can prove that it kept every digit.</summary>
internal static class ExactNumber
{
    // Longer numbers and exponents do not occur in data. They would only cost time and memory.
    private const int MaxDigits = 1000;
    private const int MaxExponent = 1000;

    /// <summary>Unscaled value without zeros at the end, and its scale. The scale is negative for large round numbers.</summary>
    private static (BigInteger Unscaled, int Scale) Normalize(string text)
    {
        int exponentAt = text.IndexOfAny(['e', 'E']);
        string mantissa = exponentAt < 0 ? text : text[..exponentAt];
        int exponent = exponentAt < 0 ? 0 : int.TryParse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out int parsed) && Math.Abs((long)parsed) <= MaxExponent ? parsed : throw Fail();
        int point = mantissa.IndexOf('.');
        int scale = point < 0 ? 0 : mantissa.Length - point - 1;
        if (point >= 0) mantissa = mantissa.Remove(point, 1);
        if (mantissa.Length > MaxDigits || !BigInteger.TryParse(mantissa, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) throw Fail();
        scale -= exponent;
        if (number.IsZero) return (number, 0);
        while (true)
        {
            var next = BigInteger.DivRem(number, 10, out var rest);
            if (!rest.IsZero) return (number, scale);
            (number, scale) = (next, scale - 1);
        }
    }

    internal static bool Same(string left, string right) => Normalize(left) == Normalize(right);

    /// <summary>Unscaled value and a scale of zero or more.</summary>
    internal static (BigInteger Unscaled, int Scale) Split(string text)
    {
        var (number, scale) = Normalize(text);
        return scale >= 0 ? (number, scale) : (number * BigInteger.Pow(10, -scale), 0);
    }

    /// <summary>
    /// Smallest common .NET number that keeps a JSON number exactly. A whole number is a long or BigInteger,
    /// another one a double as in Json.NET, or a decimal when a double would change its digits.
    /// </summary>
    internal static object Read(string text)
    {
        var (number, scale) = Normalize(text);
        if (text.IndexOfAny(['.', 'e', 'E']) < 0)
        {
            var whole = Split(text).Unscaled;
            // Without the cast to object, the result is always a BigInteger.
            return whole >= long.MinValue && whole <= long.MaxValue ? (object)(long)whole : whole;
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) && double.IsFinite(real) &&
            Normalize(real.ToString("R", CultureInfo.InvariantCulture)) == (number, scale)) return real;
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal exact) &&
            Normalize(exact.ToString(CultureInfo.InvariantCulture)) == (number, scale)) return exact;
        throw Fail();
    }

    private static FormatException Fail() => new("has a number with more digits than .NET can keep. Use text for it");
}
