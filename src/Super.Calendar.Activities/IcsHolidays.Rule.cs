using System.Globalization;
using System.Text.RegularExpressions;

namespace Super.Calendar.Activities;

internal sealed partial class IcsHolidays
{
    // Rules without an end repeat until this year. An end in the year 9999 means the same.
    private const int LastYear = 2100;
    private static readonly string[] Weekdays = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    // Days after the start that match a yearly RRULE. The start itself is the first of COUNT.
    private IEnumerable<DateTime> Repeat(int line, DateTime start, string rule)
    {
        var parts = new Dictionary<string, string>();
        foreach (string part in rule.ToUpperInvariant().Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=');
            if (pair.Length != 2 || !parts.TryAdd(pair[0], pair[1])) throw Error(line, "The RRULE cannot be read.");
        }
        bool yearly = Take("FREQ") == "YEARLY";
        Take("WKST"); // Matters only for weekly rules.
        int interval = Single("INTERVAL") ?? 1, count = Single("COUNT") ?? int.MaxValue, left = count;
        var until = Take("UNTIL") is { } limit ? Day(line, "UNTIL", limit) : DateTime.MaxValue;
        int last = count < int.MaxValue || until.Year < DateTime.MaxValue.Year ? DateTime.MaxValue.Year : LastYear;
        // A value that is written twice must not use up COUNT twice.
        var months = Numbers("BYMONTH", 1, 12)?.Distinct().ToArray();
        var monthDays = Numbers("BYMONTHDAY", -31, 31)?.Distinct().ToArray();
        var weekdays = Take("BYDAY")?.Split(',').Select(value => Weekday(line, value)).Distinct().ToArray();
        // Without BYMONTH the other two would count through the whole year.
        if (!yearly || parts.Count > 0 || months == null && (monthDays != null || weekdays != null))
            throw Error(line, "The RRULE must be yearly. It can have INTERVAL, COUNT, UNTIL and BYMONTH, " +
                              "and together with BYMONTH also BYMONTHDAY and BYDAY.");
        // RFC 5545 does not say whether such a start is a holiday, and programs disagree.
        if (start > until || months?.Contains(start.Month) == false || !Matches(start, DateTime.DaysInMonth(start.Year, start.Month)))
            throw Error(line, "DTSTART does not match the RRULE.");

        for (int year = start.Year; year <= last; year += interval)
            foreach (int month in (months ?? [start.Month]).OrderBy(month => month))
                for (int day = 1, size = DateTime.DaysInMonth(year, month); day <= size; day++)
                {
                    CountStep(line);
                    var date = new DateTime(year, month, day);
                    // A rule for 29 February has no match in most years.
                    if (date <= start || !Matches(date, size)) continue;
                    if (date > until || --left == 0) yield break;
                    yield return date;
                }

        bool Matches(DateTime date, int size) => monthDays == null && weekdays == null ? date.Day == start.Day
            : (monthDays == null || monthDays.Contains(date.Day) || monthDays.Contains(date.Day - size - 1))
              && (weekdays == null || weekdays.Any(item => item.Day == date.DayOfWeek
                  && (item.Week == 0 || item.Week == (date.Day + 6) / 7 || item.Week == -((size - date.Day) / 7 + 1))));

        string? Take(string name) => parts.Remove(name, out string? value) ? value : null;

        int? Single(string name) => Numbers(name, 1, 1000) is not { } values ? null
            : values.Length == 1 ? values[0] : throw Error(line, $"{name} in the RRULE must be one number.");

        int[]? Numbers(string name, int low, int high) => Take(name)?.Split(',').Select(value =>
            int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)
            && number != 0 && number >= low && number <= high ? number
            : throw Error(line, $"{name} in the RRULE must be from {low} to {high}.")).ToArray();
    }

    // "4TH" is the fourth Thursday, "-1MO" the last Monday and "FR" every Friday of the month.
    private static (int Week, DayOfWeek Day) Weekday(int line, string value)
    {
        var match = Regex.Match(value, "^([+-]?[1-5])?([A-Z]{2})$");
        int day = Array.IndexOf(Weekdays, match.Groups[2].Value);
        if (day < 0) throw Error(line, "BYDAY in the RRULE must be a day such as MO, 4TH or -1MO.");
        return (match.Groups[1].Success ? Number(match.Groups[1].Value) : 0, (DayOfWeek)day);
    }
}
