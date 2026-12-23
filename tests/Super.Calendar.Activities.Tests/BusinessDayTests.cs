using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class BusinessDayTests
{
    // Christmas 2026: Friday 25 and Saturday 26 December, then Friday 1 January.
    private static readonly BusinessCalendar Christmas = new("Europe/Berlin", "Mon-Fri 09:00-17:00",
        [new(2026, 12, 25), new(2026, 12, 26), new(2027, 1, 1)]);

    [Theory]
    [InlineData("2026-12-23", 5, "2026-12-31")] // Acceptance: crosses a holiday and a weekend.
    [InlineData("2026-12-31", -5, "2026-12-23")]
    [InlineData("2026-12-23", 1, "2026-12-24")]
    [InlineData("2026-12-24", 1, "2026-12-28")]
    [InlineData("2026-12-25", 1, "2026-12-28")] // The start can be a holiday.
    [InlineData("2026-12-27", -1, "2026-12-24")]
    [InlineData("2026-12-28", -1, "2026-12-24")]
    [InlineData("2026-12-25", 0, "2026-12-25")] // Zero moves nothing, even on a holiday.
    [InlineData("2026-12-23T15:30:00", 5, "2026-12-31")]
    public void AddSkipsHolidaysAndDaysOff(string start, int days, string expected) =>
        Assert.Equal(Day(expected), Christmas.AddBusinessDays(Day(start), days));

    [Theory]
    [InlineData("2026-12-23", "2026-12-31", 5)]
    [InlineData("2026-12-31", "2026-12-23", -5)]
    [InlineData("2026-12-23", "2026-12-24", 1)] // The start does not count and the end does.
    [InlineData("2026-12-23", "2026-12-23", 0)]
    [InlineData("2026-12-24", "2026-12-27", 0)]
    [InlineData("2026-12-24", "2026-12-28", 1)]
    [InlineData("2026-12-25", "2026-12-28", 1)]
    public void CountLeavesOutTheStartDate(string start, string end, int expected) =>
        Assert.Equal(expected, Christmas.CountBusinessDays(Day(start), Day(end)));

    [Theory]
    [InlineData("2026-12-24", false, "2026-12-28")]
    [InlineData("2026-12-24", true, "2026-12-24")]
    [InlineData("2026-12-25", true, "2026-12-28")]
    public void NextCanIncludeTheDateItself(string start, bool include, string expected) =>
        Assert.Equal(Day(expected), Christmas.GetNextBusinessDay(Day(start), include));

    [Fact]
    public void WeekendsAreTheDaysWithoutBusinessHours()
    {
        var gulf = new BusinessCalendar("Asia/Riyadh", "Sun-Thu 08:00-16:00", [new(2026, 9, 23)]);
        Assert.Equal([true, true, true, false, true, false, false], // Sunday 20 to Saturday 26 September
            Enumerable.Range(20, 7).Select(day => gulf.IsBusinessDay(new(2026, 9, day))));
    }

    [Theory]
    [InlineData("Europe/Berlin", "2026-12-24T23:30:00Z", false)] // Already Christmas in Berlin.
    [InlineData("America/New_York", "2026-12-24T23:30:00Z", true)]
    [InlineData("Asia/Tokyo", "2026-12-24T16:00:00Z", false)]
    public void AMomentCountsAsTheDateInTheCalendarTimeZone(string zone, string moment, bool expected)
    {
        var calendar = new BusinessCalendar(zone, "Mon-Fri 09:00-17:00", [new(2026, 12, 25)]);
        var utc = Day(moment);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(expected, calendar.IsBusinessDay(utc));
        Assert.Equal(expected, calendar.IsBusinessDay(utc.ToLocalTime()));
        Assert.Equal(new(2026, 12, 28), calendar.GetNextBusinessDay(utc));
    }

    // Many offices in America close at midnight UTC. The guide says to pass a result on with UtcDateTime.
    [Theory]
    [InlineData("America/Los_Angeles", 17, "2026-07-06")]
    [InlineData("America/Los_Angeles", 16, "2026-12-14")]
    [InlineData("America/Denver", 17, "2026-12-14")]
    [InlineData("America/New_York", 20, "2026-07-06")]
    [InlineData("America/New_York", 19, "2026-12-14")]
    public void AResultAtMidnightUtcKeepsItsDateInTheNextStep(string zone, int closing, string monday)
    {
        var calendar = new BusinessCalendar(zone, $"Mon-Fri 09:00-{closing}:00");
        foreach (var day in Enumerable.Range(0, 5).Select(number => Day(monday).AddDays(number)))
        {
            var deadline = calendar.CalculateDeadline(day, TimeSpan.FromHours(closing - 9));
            Assert.Equal(deadline, calendar.GetNextOccurrence($"0 {closing} * * MON-FRI", day));
            Assert.Equal((day.AddDays(1), day.AddHours(closing)), (deadline.UtcDateTime, deadline.DateTime));
            foreach (var value in new[] { deadline.UtcDateTime, deadline.DateTime })
            {
                Assert.True(calendar.IsBusinessDay(value));
                Assert.Equal(day, calendar.GetNextBusinessDay(value, includeDate: true));
                Assert.Equal(calendar.AddBusinessDays(day, 1), calendar.AddBusinessDays(value, 1));
                Assert.Equal(0, calendar.CountBusinessDays(day, value));
            }
        }
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void ADateWithoutATimeOfDayStaysTheSameDay(DateTimeKind kind)
    {
        // Today is a Local value at midnight. Moving it to a zone further west would give yesterday.
        var calendar = new BusinessCalendar("Pacific/Honolulu", "Mon-Fri", [new(2026, 12, 25)]);
        var date = DateTime.SpecifyKind(new(2026, 12, 28), kind);
        Assert.True(calendar.IsBusinessDay(date));
        var result = calendar.AddBusinessDays(date, 0);
        Assert.Equal((new DateTime(2026, 12, 28), DateTimeKind.Unspecified), (result, result.Kind));
    }

    [Fact]
    public void AnUnassignedDateIsAnError()
    {
        foreach (var call in new Action[]
        {
            () => Christmas.IsBusinessDay(default), () => Christmas.AddBusinessDays(default, 1),
            () => Christmas.CountBusinessDays(new(2026, 12, 23), default), () => Christmas.GetNextBusinessDay(default),
            () => Christmas.IsWithinBusinessHours(default), () => Christmas.CalculateDeadline(default, TimeSpan.Zero)
        })
            Assert.StartsWith("The date is empty (0001-01-01).", Assert.Throws<ArgumentException>(call).Message);
    }

    [Fact]
    public void ACalendarWithoutAnyBusinessDayEndsTheSearch()
    {
        var start = new DateTime(2026, 1, 1);
        var closed = new BusinessCalendar("UTC", "Mon-Sun 09:00-17:00", Enumerable.Range(-37_000, 74_000).Select(day => start.AddDays(day)));
        foreach (var call in new Action[]
        {
            () => closed.AddBusinessDays(start, 1), () => closed.AddBusinessDays(start, -1),
            () => closed.GetNextBusinessDay(start), () => closed.GetNextBusinessDay(start, includeDate: true),
            () => closed.CalculateDeadline(start, TimeSpan.Zero), () => closed.CalculateDeadline(start, TimeSpan.FromHours(1)),
            () => closed.GetNextOccurrence("0 9 * * *", start, businessDaysOnly: true)
        })
            Assert.StartsWith("The search ended after 100 years", Assert.Throws<InvalidOperationException>(call).Message);
        Assert.False(closed.IsBusinessDay(start));
        Assert.False(closed.IsWithinBusinessHours(start.AddHours(10)));
        Assert.Equal(0, closed.CountBusinessDays(start, start.AddYears(50)));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void AnAbsurdNumberOfDaysEndsTheSearch(int days) =>
        Assert.Throws<InvalidOperationException>(() => Christmas.AddBusinessDays(new(2026, 12, 23), days));

    [Fact]
    public void TheEndOfTheDateRangeIsAnErrorAndNotALoop() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Christmas.AddBusinessDays(DateTime.MaxValue, 10));

    [Fact]
    public void HolidaysAreSortedAndMergedAndMustBeWholeDays()
    {
        var calendar = new BusinessCalendar("UTC", "Mon-Fri", [new(2027, 1, 1), new(2026, 12, 25), new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc)]);
        Assert.Equal([new(2026, 12, 25), new(2027, 1, 1)], calendar.Holidays);
        Assert.Equal("Mon-Fri (UTC, 2 holidays)", calendar.ToString());
        foreach (var invalid in new DateTime[] { new(2026, 12, 25, 8, 0, 0), default })
            Assert.StartsWith("Holiday 2 is not a date without a time of day.", Assert.Throws<ArgumentException>(
                () => new BusinessCalendar("UTC", "Mon-Fri", [new(2027, 1, 1), invalid])).Message);
    }

    private static DateTime Day(string text) =>
        DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
}
