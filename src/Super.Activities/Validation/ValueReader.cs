using System.Globalization;
using System.Security;
using System.Text.RegularExpressions;

namespace Super.Activities;

/// <summary>Reads arguments and table cells. Text values follow the chosen culture.</summary>
internal sealed class ValueReader(CultureInfo culture)
{
    // Read the same way in every culture and the only formats for a bound. K is an optional Z or offset.
    private static readonly string[] IsoDates =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mmK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK"
    ];
    private readonly Lazy<string[]> _dates = new(() => [.. DatePatterns(culture.DateTimeFormat)]);

    // Bounds never depend on the culture, so a rule means the same on every Robot.
    internal static decimal? Bound(string text) => ParseNumber(text, CultureInfo.InvariantCulture);
    internal static DateTime? DateBound(string text) => ParseDate(text, IsoDates, CultureInfo.InvariantCulture);

    // Excel leaves cells with spaces behind. They count as missing, like Nothing, DBNull and an empty password.
    internal static bool IsBlank(object? value) =>
        value is null or DBNull or SecureString { Length: 0 } || value is string text && string.IsNullOrWhiteSpace(text);

    internal decimal? Number(object value) => value switch
    {
        string text => ParseNumber(text, culture),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        // Excel returns Double. NaN, infinity and numbers beyond Decimal fail this comparison.
        float or double when Math.Abs(Convert.ToDouble(value)) < 7.9e28 => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        _ => null
    };

    // Keeps the clock time as written. An offset is accepted but never converted to another time zone.
    internal DateTime? Date(object value) => value switch
    {
        DateTime date => date,
        DateTimeOffset date => date.DateTime,
        DateOnly date => date.ToDateTime(TimeOnly.MinValue),
        // The Thai and Arabic calendars would read an ISO year as a different one.
        string text => DateBound(text) ?? ParseDate(text, _dates.Value, culture),
        _ => null
    };

    // The characters of a value, or null if it has no unambiguous text.
    internal static string? Text(object value) => value switch
    {
        string text => text,
        char character => character.ToString(),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal =>
            Convert.ToString(value, CultureInfo.InvariantCulture),
        // Excel and Double keep 15 digits. An account number with more has already lost some.
        float or double when Math.Abs(Convert.ToDouble(value)) < 1e15 => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null
    };

    // Without thousands separators, which would silently turn "1,5" into 15 in the invariant culture.
    private static decimal? ParseNumber(string text, CultureInfo culture) =>
        decimal.TryParse(text, NumberStyles.Float, culture, out var number) ? number : null;

    private static DateTime? ParseDate(string text, string[] patterns, CultureInfo culture) =>
        DateTimeOffset.TryParseExact(text, patterns, culture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
            out var date) ? date.DateTime : null;

    // Only patterns with a day, month and year. The general parser also accepts "1.5" and "10:30" as dates.
    // A one-digit pattern reads both 1/2/2026 and 01/02/2026.
    private static IEnumerable<string> DatePatterns(DateTimeFormatInfo format) =>
        "dDfFgG".SelectMany(kind => format.GetAllDateTimePatterns(kind))
            .Select(pattern => Regex.Replace(pattern, "(?<!d)dd(?!d)|(?<!M)MM(?!M)", match => match.Value[..1])).Distinct();
}
