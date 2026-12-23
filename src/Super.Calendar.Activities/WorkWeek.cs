using System.Globalization;

namespace Super.Calendar.Activities;

/// <summary>Reads working days and hours, such as <c>Mon-Fri 09:00-17:00; Sat 10:00-14:00</c>.</summary>
internal static class WorkWeek
{
    /// <summary>Opening and closing time since midnight. The closing time can lie on the next day.</summary>
    internal readonly record struct Shift(TimeSpan Open, TimeSpan Close);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Returns the shifts of each <see cref="DayOfWeek"/> in order.</summary>
    internal static IReadOnlyList<Shift>[] Parse(string text)
    {
        var week = Enumerable.Range(0, 7).Select(_ => new List<Shift>()).ToArray();
        foreach (string rule in Split(text ?? "", ';').Where(rule => rule.Length > 0))
        {
            int hours = rule.IndexOfAny(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9']);
            // Days without hours are open around the clock.
            var shifts = hours < 0 ? [new(TimeSpan.Zero, Day)] : Split(rule[hours..], ',').Select(ParseShift).ToArray();
            foreach (int day in Split(hours < 0 ? rule : rule[..hours], ',').SelectMany(ParseDays))
                week[day].AddRange(shifts);
        }

        var all = week.SelectMany((shifts, day) => shifts.Select(shift => new Shift(day * Day + shift.Open, day * Day + shift.Close)))
            .OrderBy(shift => shift.Open).ToArray();
        if (all.Length == 0) throw Invalid("have no working day");
        for (int i = 0; i < all.Length; i++)
        {
            // The last shift of the week can run into the first one.
            var next = i + 1 < all.Length ? all[i + 1].Open : all[0].Open + 7 * Day;
            if (all[i].Close > next) throw Invalid($"overlap on {(DayOfWeek)all[i].Open.Days}");
        }
        return week.Select(shifts => shifts.OrderBy(shift => shift.Open).ToArray()).ToArray();

        IEnumerable<int> ParseDays(string range)
        {
            var names = Split(range, '-');
            if (names.Length > 2) throw Invalid($"contain the unknown days '{range}'");
            // Sat-Mon runs over the end of the week.
            int day = ParseDay(names[0]), last = ParseDay(names[^1]);
            for (; day != last; day = (day + 1) % 7) yield return day;
            yield return last;
        }

        // The names are always English, so the culture of the machine does not matter.
        int ParseDay(string name)
        {
            int day = name.Length < 2 ? -1
                : Array.FindIndex(Enum.GetNames<DayOfWeek>(), full => full.StartsWith(name, StringComparison.OrdinalIgnoreCase));
            return day >= 0 ? day : throw Invalid($"contain the unknown day '{name}'");
        }

        Shift ParseShift(string range)
        {
            var times = Split(range, '-');
            if (times.Length != 2 || ParseTime(times[0]) is not { } open || open == Day || ParseTime(times[1]) is not { } close)
                throw Invalid($"contain the unknown time '{range}'");
            return new(open, close > open ? close : close + Day);
        }

        ArgumentException Invalid(string problem) => new(
            $"The business hours '{text}' {problem}. Write them like 'Mon-Fri 09:00-17:00; Sat 10:00-14:00'.", "businessHours");
    }

    private static TimeSpan? ParseTime(string text) => text == "24:00" ? Day
        : TimeOnly.TryParseExact(text, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.ToTimeSpan() : null;

    private static string[] Split(string text, char separator) => text.Split(separator, StringSplitOptions.TrimEntries);
}
