using Cronos;

namespace Super.Calendar.Activities;

public sealed partial class BusinessCalendar
{
    /// <summary>
    /// Checks whether a time falls into the business hours. The opening time counts and the closing time does not.
    /// </summary>
    /// <param name="time">A time without a time zone is read in the calendar's time zone.</param>
    public bool IsWithinBusinessHours(DateTime time)
    {
        var instant = ToInstant(time);
        // Hours that cross midnight belong to the day they start on.
        return new[] { instant.Date.AddDays(-1), instant.Date }.Where(IsOpen).SelectMany(Shifts)
            .Any(shift => shift.Open <= instant && instant < shift.Close);
    }

    /// <summary>Adds business time to a start time. Time outside the business hours does not count.</summary>
    /// <param name="start">A time without a time zone is read in the calendar's time zone.</param>
    /// <param name="duration">Business time to add, such as eight hours. Zero returns the first business moment.</param>
    /// <returns>
    /// The deadline with the offset of the calendar's time zone. A duration that ends exactly at closing time
    /// returns that closing time and not the next opening.
    /// </returns>
    public DateTimeOffset CalculateDeadline(DateTime start, TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "The duration must not be negative.");
        var position = ToInstant(start);
        // Yesterday's hours can cross midnight, so the search starts one day early.
        foreach (var shift in BusinessDays(position.Date.AddDays(-2), 1).SelectMany(Shifts))
        {
            var from = shift.Open > position ? shift.Open : position;
            if (from >= shift.Close) continue;
            if (duration <= shift.Close - from) return TimeZoneInfo.ConvertTime(from + duration, _zone);
            duration -= shift.Close - from;
            position = shift.Close;
        }
        throw NothingFound();
    }

    /// <summary>Finds the next time after a start time that matches a cron expression in the calendar's time zone.</summary>
    /// <param name="cronExpression">Five fields starting with minutes, or six fields starting with seconds.</param>
    /// <param name="after">The result is always later. A time without a time zone is read in the calendar's time zone.</param>
    /// <param name="businessDaysOnly">Skip matches on holidays and days off. The business hours do not matter.</param>
    public DateTimeOffset GetNextOccurrence(string cronExpression, DateTime after, bool businessDaysOnly = false)
    {
        var cron = CronSchedule.Parse(cronExpression);
        var start = ToInstant(after);
        var next = Next(cron, start);
        while (next is { } match && (match - start).TotalDays <= SearchDays)
        {
            if (!businessDaysOnly || IsOpen(match.Date)) return match;
            // Continue right before the next business day. A match at midnight counts even if the clock skips it.
            var day = BusinessDays(match.Date, 1).First();
            next = Next(cron, TimeZones.At(_zone, day).AddTicks(-1));
        }
        throw NothingFound();
    }

    // Cronos asks .NET for skipped times, which misses some of them (see TimeZones.At). Its match can then have a
    // wrong offset and lie before the start. A workflow that waits for one match after another would never end.
    private DateTimeOffset? Next(CronExpression cron, DateTimeOffset start)
    {
        for (var from = start; cron.GetNextOccurrence(from, _zone) is { } match; from = from.AddMinutes(1))
        {
            if (_zone.GetUtcOffset(match) != match.Offset) match = TimeZones.At(_zone, match.DateTime);
            if (match > start) return match;
        }
        return null;
    }

    private IEnumerable<(DateTimeOffset Open, DateTimeOffset Close)> Shifts(DateTime day) =>
        _week[(int)day.DayOfWeek].Select(shift =>
            (TimeZones.At(_zone, day + shift.Open), TimeZones.At(_zone, day + shift.Close, secondPass: true)));

    // A value without a time zone shows the time on a clock at the calendar's location.
    // Utc and Local values, such as DateTime.Now, already name one moment.
    private DateTimeOffset ToInstant(DateTime value) => Assigned(value).Kind == DateTimeKind.Unspecified
        ? TimeZones.At(_zone, value)
        : TimeZoneInfo.ConvertTime(new DateTimeOffset(value), _zone);

    // A value without a time zone keeps its date, and so does DateTime.Today, which is Local and at midnight.
    // A moment such as DateTime.Now is moved to the calendar's time zone first, because the robot's clock can
    // already show another day. A Utc value is always a moment. Midnight UTC is 17:00 in Los Angeles in summer.
    private DateTime ToDay(DateTime value)
    {
        if (Assigned(value).Kind == DateTimeKind.Utc || value.Kind == DateTimeKind.Local && value.TimeOfDay != TimeSpan.Zero)
            value = ToInstant(value).DateTime;
        return DateTime.SpecifyKind(value.Date, DateTimeKind.Unspecified);
    }

    private static DateTime Assigned(DateTime value) => value != default ? value
        : throw new ArgumentException("The date is empty (0001-01-01). Assign a value to the date variable first.");
}
