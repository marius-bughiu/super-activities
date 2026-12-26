using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.Data.Activities;

/// <summary>
/// Reads dates in the way a culture writes them, with a day, a month and a year of four digits. DateTime.Parse also
/// accepts a part of a date, such as 10:30 or 1.5, and takes the rest from today.
/// </summary>
internal sealed class CultureDate
{
    private static readonly ConcurrentDictionary<string, CultureDate> Known = new();
    // .NET 6 loses the space before AM and PM in the patterns of new ICU versions, so do not rely on those alone.
    private static readonly string[] Clocks = ["H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF", "h:mm tt", "h:mm:ss tt"];

    private readonly DateTimeFormatInfo _format;
    private readonly string[] _patterns;

    private CultureDate(CultureInfo culture)
    {
        _format = (DateTimeFormatInfo)culture.DateTimeFormat.Clone();
        _format.AMDesignator = Spaces(_format.AMDesignator);
        _format.PMDesignator = Spaces(_format.PMDesignator);
        // Only the usual pattern decides about the order of numbers. A name of the month is clear in every pattern.
        string[] dates = [_format.ShortDatePattern, .. _format.GetAllDateTimePatterns('d').Concat(_format.GetAllDateTimePatterns('D')).Where(one => one.Contains("MMM"))];
        dates = [.. dates.Select(Lenient).Where(one => one.Contains("yyyy") && one.Contains('M') && Regex.IsMatch(one, "(?<!d)d(?!d)")).Distinct()];
        string[] times = [.. Clocks.Concat(_format.GetAllDateTimePatterns('t')).Concat(_format.GetAllDateTimePatterns('T')).Select(Lenient).Distinct()];
        _patterns = [.. dates, .. dates.SelectMany(date => times.Select(time => date + " " + time))];
    }

    internal static bool TryParse(string text, CultureInfo culture, out DateTime value)
    {
        var known = Known.GetOrAdd(culture.Name, _ => new(culture));
        return DateTime.TryParseExact(Spaces(text), known._patterns, known._format, DateTimeStyles.None, out value);
    }

    // Accepts 1.5.2026 for dd.MM.yyyy and never fewer than four digits for the year. Quoted text stays.
    private static string Lenient(string pattern) => Regex.Replace(Spaces(pattern), @"'[^']*'|\\.|d+|M+|y+|H+|h+", match => match.Value switch
    {
        "dd" => "d",
        "MM" => "M",
        "HH" => "H",
        "hh" => "h",
        ['y', ..] => "yyyy",
        var other => other
    });

    // Some cultures use kinds of spaces that files rarely contain.
    private static string Spaces(string text) => text.Replace('\u00A0', ' ').Replace('\u202F', ' ');
}
