using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Super.Calendar.Activities;

/// <summary>
/// Reads the whole-day events of an iCalendar file (RFC 5545). Supports yearly rules, which is what holiday
/// calendars use. Every other rule and every event with a time of day is an error.
/// </summary>
internal sealed partial class IcsHolidays
{
    private const int MaxEventDays = 366;
    // Far above any real calendar. Ends the work on a broken or hostile file within seconds.
    private const int MaxSteps = 20_000_000;
    private int _steps;

    private sealed class Event(int line)
    {
        internal int Line => line;
        internal string Uid = "";
        internal DateTime? Start, End, Replaces;
        internal int? Days;
        internal string? Rule;
        internal bool Cancelled;
        internal readonly List<DateTime> Extra = [];
        internal readonly HashSet<DateTime> Except = [];
        internal readonly HashSet<string> Names = [];
    }

    internal static DateTime[] Read(string text) => new IcsHolidays().Expand(ReadEvents(text));

    private DateTime[] Expand(List<Event> events)
    {
        // An event with RECURRENCE-ID replaces one day of the repeating event with the same UID.
        // Without a UID it could remove the day of any other event.
        if (events.Find(item => item.Replaces != null && item.Uid.Length == 0) is { } unknown)
            throw Error(unknown.Line, "RECURRENCE-ID needs the UID of the repeating event.");
        CheckVersions(events);
        var replaced = events.Where(item => item.Replaces != null).GroupBy(item => item.Uid)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Replaces!.Value).ToHashSet());
        var dates = new HashSet<DateTime>();
        foreach (var item in events.Where(item => !item.Cancelled))
        {
            if (item.Start is not { } first) throw Error(item.Line, "The event has no DTSTART.");
            // DTEND names the first day after the event. Without an end the event lasts one day.
            if (item.Days != null && item.End != null) throw Error(item.Line, "The event has both DTEND and DURATION.");
            int days = item.Days ?? (item.End is { } end && end != first ? (end - first).Days : 1);
            if (days is < 1 or > MaxEventDays) throw Error(item.Line, $"The event must last 1 to {MaxEventDays} days.");

            var starts = item.Extra.Prepend(first).Concat(item.Rule == null ? [] : Repeat(item.Line, first, item.Rule));
            if (item.Replaces == null)
            {
                var moved = replaced.GetValueOrDefault(item.Uid) ?? [];
                starts = starts.Where(start => !item.Except.Contains(start) && !moved.Contains(start));
            }
            foreach (var start in starts)
            {
                if (start > DateTime.MaxValue.Date.AddDays(1 - days)) throw Error(item.Line, "The event ends after the year 9999.");
                for (int day = 0; day < days; day++)
                {
                    CountStep(item.Line);
                    dates.Add(start.AddDays(day));
                }
            }
        }
        return [.. dates];
    }

    // Two versions of one event do not say which one counts. A canceled holiday could stay in the calendar.
    private static void CheckVersions(List<Event> events)
    {
        var versions = new Dictionary<(string Uid, DateTime? Replaces), Event>();
        foreach (var item in events.Where(item => item.Uid.Length > 0))
        {
            if (versions.TryAdd((item.Uid, item.Replaces), item)) continue;
            if (item.Replaces != null) throw Error(item.Line, "Another event has the same UID and RECURRENCE-ID.");
            if (item.Cancelled != versions[(item.Uid, null)].Cancelled)
                throw Error(item.Line, "Two events have the same UID and only one of them is canceled.");
        }
    }

    private void CountStep(int line)
    {
        if (++_steps > MaxSteps) throw Error(line, "The events repeat too often.");
    }

    private static List<Event> ReadEvents(string text)
    {
        var events = new List<Event>();
        // The components around the current line. Only a VEVENT has an event.
        var open = new Stack<(string Name, Event? Event)>();
        int last = 0;
        foreach (var (line, content) in Unfold(text))
        {
            last = line;
            var (name, parameters, value) = Split(line, content);
            if (name == "BEGIN")
            {
                string component = value.ToUpperInvariant();
                open.Push((component, component == "VEVENT" ? new Event(line) : null));
            }
            else if (name == "END")
            {
                if (!open.TryPop(out var component) || component.Name != value.ToUpperInvariant())
                    throw Error(line, $"END:{value} does not match.");
                if (component.Event != null) events.Add(component.Event);
            }
            // Alarms inside an event have their own properties.
            else if (open.TryPeek(out var component) && component.Event != null)
            {
                ReadProperty(component.Event, line, name, parameters, value);
            }
        }
        // A download that stopped early would lose holidays.
        return open.Count == 0 ? events : throw Error(last, $"END:{open.Peek().Name} is missing. The file is incomplete.");
    }

    private static void ReadProperty(Event item, int line, string name, string parameters, string value)
    {
        // An event has each of these at most once. The first of two dates would get lost without an error.
        if (name is "UID" or "STATUS" or "DTSTART" or "DTEND" or "DURATION" or "RECURRENCE-ID" && !item.Names.Add(name))
            throw Error(line, $"The event has more than one {name}.");
        switch (name)
        {
            case "UID": item.Uid = value; break;
            case "STATUS": item.Cancelled = value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
            case "DTSTART": item.Start = Day(line, name, value); break;
            case "DTEND": item.End = Day(line, name, value); break;
            case "DURATION":
                var match = Regex.Match(value, @"^\+?P([0-9]{1,3})([DW])$");
                if (!match.Success) throw Error(line, "DURATION must be in whole days or weeks, such as P2D.");
                item.Days = Number(match.Groups[1].Value) * (match.Groups[2].Value == "W" ? 7 : 1);
                break;
            case "RRULE" when item.Rule == null: item.Rule = value; break;
            case "RDATE": item.Extra.AddRange(value.Split(',').Select(day => Day(line, name, day))); break;
            case "EXDATE": item.Except.UnionWith(value.Split(',').Select(day => Day(line, name, day))); break;
            case "RECURRENCE-ID" when !parameters.Contains("RANGE", StringComparison.OrdinalIgnoreCase):
                item.Replaces = Day(line, name, value);
                break;
            case "RRULE" or "EXRULE" or "RECURRENCE-ID": throw Error(line, $"This use of {name} is not supported.");
        }
    }

    // Some programs write whole days as midnight to midnight. Any other time is not a day off.
    private static DateTime Day(int line, string name, string value)
    {
        string[] formats = ["yyyyMMdd", "yyyyMMdd'T000000'", "yyyyMMdd'T000000Z'"];
        return DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day
            : throw Error(line, $"{name} must be a whole day, such as 20261225. Remove events with a time of day.");
    }

    private static int Number(string digits) => int.Parse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    // A line that starts with a space or a tab continues the line above.
    private static IEnumerable<(int Line, string Content)> Unfold(string text)
    {
        var content = new StringBuilder();
        int start = 0, number = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (line.StartsWith(' ') || line.StartsWith('\t'))
            {
                content.Append(line, 1, line.Length - 1);
                continue;
            }
            if (content.Length > 0) yield return (start, content.ToString());
            content.Clear().Append(line);
            start = number;
        }
        if (content.Length > 0) yield return (start, content.ToString());
    }

    // NAME;PARAMETER="quoted: text":value
    private static (string Name, string Parameters, string Value) Split(int line, string content)
    {
        bool quoted = false;
        for (int i = 0; i < content.Length; i++)
        {
            if (content[i] == '"') quoted = !quoted;
            if (content[i] != ':' || quoted) continue;
            string name = content[..i].Split(';')[0];
            return (name.ToUpperInvariant(), content[name.Length..i], content[(i + 1)..].Trim());
        }
        throw Error(line, "The line is not an iCalendar property.");
    }

    private static ArgumentException Error(int line, string problem) => new($"iCalendar line {line}: {problem}", "text");
}
