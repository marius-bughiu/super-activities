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
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd H:mmK", "yyyy-MM-dd H:mm:ss.FFFFFFFK"
    ];
    // Can follow every date. Excel writes a 24-hour time also in countries that use AM and PM.
    private static readonly string[] Times = ["", " H:mm", " H:mm:ss.FFFFFFF", " h:mm tt", " h:mm:ss tt"];
    private readonly Lazy<string[]> _dates = new(() => [.. DatePatterns(culture.DateTimeFormat)]);

    // Bounds never depend on the culture, so a rule means the same on every Robot. A rounded one would mean something else.
    internal static (decimal Value, int Lost)? Bound(string text) =>
        ParseNumber(text, CultureInfo.InvariantCulture) is { Lost: 0 } number ? number : null;
    internal static DateTime? DateBound(string text) => ParseDate(text, IsoDates, CultureInfo.InvariantCulture);

    // Excel leaves cells with spaces behind. They count as missing, like Nothing, DBNull and an empty password.
    internal static bool IsBlank(object? value) =>
        value is null or DBNull or SecureString { Length: 0 } || value is string text && string.IsNullOrWhiteSpace(text);

    internal (decimal Value, int Lost)? Number(object value) => value switch
    {
        string text => ParseNumber(text, culture),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal => (Convert.ToDecimal(value, CultureInfo.InvariantCulture), 0),
        // Excel returns Double. The error of a calculation such as 1.1 * 3, which gives 3.3000000000000003, does not count.
        double number => ParseNumber(number.ToString("G15", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
        float number => ParseNumber(number.ToString("G7", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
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
        // A type that rounds keeps 15 or 7 digits. An account number with more has already lost some.
        double number when Math.Abs(number) < 1e15 => number.ToString(CultureInfo.InvariantCulture),
        float number when Math.Abs(number) < 1e7f => number.ToString(CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>
    /// Reads a number and the sign of what Decimal rounds away after 28 digits. Comparing both keeps 1e-29 above 0
    /// and apart from whole numbers. Null also for NaN, infinity and numbers that are too large for Decimal.
    /// </summary>
    internal static (decimal Value, int Lost)? ParseNumber(string text, CultureInfo culture)
    {
        // Without thousands separators, which would silently turn "1,5" into 15 in the invariant culture.
        if (!decimal.TryParse(text, NumberStyles.Float, culture, out var number)) return null;
        static string Digits(string text) => string.Concat(text.Where(static c => c is >= '0' and <= '9')).Trim('0');
        var written = text.Split('e', 'E')[0];
        var (digits, kept) = (Digits(written), Digits(number.ToString(CultureInfo.InvariantCulture)));
        // Rounding 9.99 up to 10 changes the first digit. In all other cases the digits are in the order of the numbers.
        var lost = kept == "1" && digits[0] != '1' ? -1 : Math.Sign(string.CompareOrdinal(digits, kept));
        return (number, written.Contains('-') || written.Contains(culture.NumberFormat.NegativeSign) ? -lost : lost);
    }

    private static DateTime? ParseDate(string text, string[] patterns, CultureInfo culture) =>
        DateTimeOffset.TryParseExact(text, patterns, culture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
            out var date) ? date.DateTime : null;

    // Only patterns with a day, month and year. The general parser also accepts "1.5" and "10:30" as dates.
    // The culture's own times come last. Some have a 12-hour time without AM or PM, which reads 12:30 as 00:30.
    private static IEnumerable<string> DatePatterns(DateTimeFormatInfo format)
    {
        IEnumerable<string> Patterns(string kinds) => kinds.SelectMany(kind => format.GetAllDateTimePatterns(kind));
        return Patterns("dD").SelectMany(date => Times.Select(time => date + time)).Concat(Patterns("fFgG"))
            // Arabic dates have invisible direction marks that nobody types.
            .SelectMany(pattern => new[] { pattern, pattern.Replace("\u200F", "") }).Select(Relax).Distinct();
    }

    // A one-digit pattern reads both 1/2/2026 8:30 and 01/02/2026 08:30. .NET 6 needs ordinary spaces in it.
    private static string Relax(string pattern) =>
        Regex.Replace(Regex.Replace(pattern, @"\s", " "), "(?<!d)dd(?!d)|(?<!M)MM(?!M)|HH|hh", match => match.Value[..1]);
}
