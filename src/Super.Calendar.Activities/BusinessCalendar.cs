using System.Diagnostics.CodeAnalysis;
using System.Runtime.Serialization;

namespace Super.Calendar.Activities;

/// <summary>
/// The time zone, business hours and holidays that all calendar activities share.
/// A calendar never changes. Keep it in one workflow variable.
/// </summary>
/// <remarks>
/// A UTC value, such as <see cref="DateTimeOffset.UtcDateTime"/> of a result, is converted to the calendar's time
/// zone. A value without a time zone is read in that zone. Methods for dates take <see cref="DateTime.Today"/> as written.
/// </remarks>
[DataContract]
public sealed partial class BusinessCalendar
{
    // Holidays can cover every working day. Such a search must end with an error, so it stops after 100 years.
    private const int SearchDays = 36_525;

    [DataMember(Name = "Holidays")]
    private readonly DateTime[] _holidays;
    private TimeZoneInfo _zone;
    private IReadOnlyList<WorkWeek.Shift>[] _week;
    private HashSet<DateTime> _closed;

    /// <summary>Creates a calendar.</summary>
    /// <param name="timeZone">IANA or Windows time zone ID, such as <c>Europe/Berlin</c>.</param>
    /// <param name="businessHours">Working days and their hours, such as <c>Mon-Fri 09:00-17:00; Sat 10:00-14:00</c>.</param>
    /// <param name="holidays">Days without business hours. <see cref="HolidayReader"/> reads them from common formats.</param>
    public BusinessCalendar(string timeZone, string businessHours, IEnumerable<DateTime>? holidays = null)
    {
        TimeZone = timeZone;
        BusinessHours = businessHours;
        _holidays = (holidays ?? []).Select(WholeDay).Distinct().OrderBy(day => day).ToArray();
        Load();
    }

    /// <summary>Time zone ID that the calendar was created with.</summary>
    [DataMember]
    public string TimeZone { get; private set; }

    /// <summary>Working days and hours that the calendar was created with.</summary>
    [DataMember]
    public string BusinessHours { get; private set; }

    /// <summary>All holidays, each once and in order.</summary>
    public IReadOnlyList<DateTime> Holidays => Array.AsReadOnly(_holidays);

    // A persisted workflow restores only the values above.
    [OnDeserialized]
    private void Load(StreamingContext context) => Load();

    [MemberNotNull(nameof(_zone), nameof(_week), nameof(_closed))]
    private void Load()
    {
        _zone = TimeZones.Find(TimeZone);
        _week = WorkWeek.Parse(BusinessHours);
        _closed = [.. _holidays];
    }

    /// <summary>Checks whether a date is a working day and not a holiday.</summary>
    public bool IsBusinessDay(DateTime date) => IsOpen(ToDay(date));

    /// <summary>Moves a number of business days. The start date itself does not count.</summary>
    /// <param name="date">Start date. It can be a holiday or a day off.</param>
    /// <param name="days">Positive to move forward, negative to move back. Zero returns the start date unchanged.</param>
    /// <returns>The resulting date at midnight.</returns>
    public DateTime AddBusinessDays(DateTime date, int days)
    {
        var start = ToDay(date);
        return days == 0 ? start : BusinessDays(start, Math.Sign(days)).ElementAt((int)(Math.Abs((long)days) - 1));
    }

    /// <summary>
    /// Counts the business days after a start date up to and including an end date.
    /// The result undoes <see cref="AddBusinessDays"/> and is negative if the end lies before the start.
    /// </summary>
    public int CountBusinessDays(DateTime start, DateTime end)
    {
        var (day, last) = (ToDay(start), ToDay(end));
        int step = Math.Sign((last - day).Ticks), count = 0;
        while (day != last)
        {
            day = day.AddDays(step);
            if (IsOpen(day)) count += step;
        }
        return count;
    }

    /// <summary>Finds the next business day after a date.</summary>
    /// <param name="date">Date to start from.</param>
    /// <param name="includeDate">Return the date itself if it is a business day.</param>
    /// <returns>The business day at midnight.</returns>
    public DateTime GetNextBusinessDay(DateTime date, bool includeDate = false)
    {
        var start = ToDay(date);
        return includeDate && IsOpen(start) ? start : BusinessDays(start, 1).First();
    }

    /// <summary>Returns a short description without the holidays.</summary>
    public override string ToString() => $"{BusinessHours} ({TimeZone}, {_holidays.Length} holidays)";

    private bool IsOpen(DateTime day) => _week[(int)day.DayOfWeek].Count > 0 && !_closed.Contains(day);

    // Business days after the start, or before it, nearest first.
    private IEnumerable<DateTime> BusinessDays(DateTime start, int step)
    {
        for (int i = 1; i <= SearchDays; i++)
        {
            var day = start.AddDays((long)i * step);
            if (IsOpen(day)) yield return day;
        }
        throw NothingFound();
    }

    // Holidays are plain dates. A time of day hints at a wrong column or an unwanted time zone conversion.
    private static DateTime WholeDay(DateTime value, int index) => value != default && value.TimeOfDay == TimeSpan.Zero
        ? DateTime.SpecifyKind(value, DateTimeKind.Unspecified)
        : throw new ArgumentException($"Holiday {index + 1} is not a date without a time of day.", "holidays");

    private static InvalidOperationException NothingFound() => new(
        "The search ended after 100 years without a result. Check the business hours, the holidays and the requested amount.");
}
