using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class DeadlineTests
{
    private const string Office = "Mon-Fri 09:00-17:00";

    // Acceptance: eight business hours from Friday 15:00, also when the clocks change on that weekend.
    [Theory]
    [InlineData("2026-03-20 15:00", "2026-03-23 15:00 +01:00")]
    [InlineData("2026-03-27 15:00", "2026-03-30 15:00 +02:00")]
    [InlineData("2026-10-23 15:00", "2026-10-26 15:00 +01:00")]
    public void EightHoursFromFridayAfternoonEndOnMondayAfternoon(string start, string expected) =>
        AssertDeadline(expected, new("Europe/Berlin", Office), start, 8);

    [Theory]
    [InlineData("2026-03-02 09:00", 8, "2026-03-02 17:00 +01:00")] // Ends exactly at closing time.
    [InlineData("2026-03-02 09:00", 8.5, "2026-03-03 09:30 +01:00")]
    [InlineData("2026-03-02 06:00", 1, "2026-03-02 10:00 +01:00")] // Starts before opening.
    [InlineData("2026-03-02 17:00", 1, "2026-03-03 10:00 +01:00")] // Closing time is outside.
    [InlineData("2026-03-07 12:00", 1, "2026-03-09 10:00 +01:00")] // Saturday.
    [InlineData("2026-03-04 12:00", 1, "2026-03-05 10:00 +01:00")] // A holiday on Wednesday.
    [InlineData("2026-03-03 16:00", 2, "2026-03-05 10:00 +01:00")] // Crosses that holiday.
    [InlineData("2026-03-02 12:00", 0, "2026-03-02 12:00 +01:00")] // Zero returns a start inside business hours.
    [InlineData("2026-03-02 17:00", 0, "2026-03-03 09:00 +01:00")] // Otherwise it returns the next opening.
    [InlineData("2026-03-06 18:00", 0, "2026-03-09 09:00 +01:00")]
    public void OnlyBusinessTimeCounts(string start, double hours, string expected) =>
        AssertDeadline(expected, new("Europe/Berlin", Office, [new(2026, 3, 4)]), start, hours);

    [Theory]
    [InlineData("2026-03-02 11:00", 2, "2026-03-02 14:00 +01:00")]
    [InlineData("2026-03-02 12:30", 1, "2026-03-02 14:00 +01:00")] // Starts in the lunch break.
    [InlineData("2026-03-02 11:00", 1, "2026-03-02 12:00 +01:00")]
    [InlineData("2026-03-06 12:00", 5, "2026-03-09 11:00 +01:00")] // Friday ends at 14:00.
    public void EveryIntervalOfADayCounts(string start, double hours, string expected) =>
        AssertDeadline(expected, new("Europe/Berlin", "Mon-Thu 08:00-12:00, 13:00-17:00; Fri 08:00-14:00"), start, hours);

    // A night shift is an hour shorter in spring and an hour longer in autumn.
    [Theory]
    [InlineData("Europe/Berlin", "2026-03-28 22:00", 7, "2026-03-29 06:00 +02:00")]
    [InlineData("Europe/Berlin", "2026-03-28 22:00", 5, "2026-03-29 04:00 +02:00")]
    [InlineData("Europe/Berlin", "2026-10-24 22:00", 9, "2026-10-25 06:00 +01:00")]
    [InlineData("Europe/Berlin", "2026-10-24 22:00", 4.5, "2026-10-25 02:30 +02:00")] // The first 02:30.
    [InlineData("Europe/Berlin", "2026-10-24 22:00", 5.5, "2026-10-25 02:30 +01:00")] // The second 02:30.
    [InlineData("America/New_York", "2026-03-07 22:00", 7, "2026-03-08 06:00 -04:00")]
    [InlineData("America/New_York", "2026-10-31 22:00", 9, "2026-11-01 06:00 -05:00")]
    [InlineData("Asia/Kolkata", "2026-03-28 22:00", 8, "2026-03-29 06:00 +05:30")]
    [InlineData("Australia/Lord_Howe", "2026-04-04 22:00", 8.5, "2026-04-05 06:00 +10:30")] // Changes by 30 minutes.
    [InlineData("Australia/Lord_Howe", "2026-10-03 22:00", 7.5, "2026-10-04 06:00 +11:00")]
    public void HoursThatAClockChangeSkipsOrRepeatsCountAsElapsedTime(string zone, string start, double hours, string expected) =>
        AssertDeadline(expected, new(zone, "Mon-Sun 22:00-06:00"), start, hours);

    // The clock jumps from 02:00 to 03:00 on 29 March and from 03:00 back to 02:00 on 25 October.
    [Theory]
    [InlineData("02:30-10:00", "2026-03-29 00:00", 0, "2026-03-29 03:00 +02:00")] // A skipped opening moves to 03:00.
    [InlineData("02:30-10:00", "2026-03-29 00:00", 7, "2026-03-29 10:00 +02:00")]
    [InlineData("00:00-02:30", "2026-03-29 00:00", 2, "2026-03-29 03:00 +02:00")] // A skipped closing does as well.
    [InlineData("02:10-02:50", "2026-03-29 00:00", 0, "2026-03-30 02:10 +02:00")] // Nothing is left of this shift.
    [InlineData("02:30-10:00", "2026-10-25 00:00", 0, "2026-10-25 02:30 +02:00")] // Opens at the first 02:30.
    [InlineData("02:30-10:00", "2026-10-25 00:00", 8.5, "2026-10-25 10:00 +01:00")]
    [InlineData("00:00-02:30", "2026-10-25 00:00", 3.5, "2026-10-25 02:30 +01:00")] // Closes at the second 02:30.
    [InlineData("00:00-02:30, 02:30-10:00", "2026-10-25 00:00", 11, "2026-10-25 10:00 +01:00")] // Counts the overlap once.
    public void ShiftsThatStartOrEndInTheChangedHourLoseNoTime(string hours, string start, double duration, string expected) =>
        AssertDeadline(expected, new("Europe/Berlin", "Mon-Sun " + hours), start, duration);

    [Fact]
    public void AStartInTheSkippedOrRepeatedHourIsReadLikeAnOpeningTime()
    {
        var calendar = new BusinessCalendar("Europe/Berlin", "Mon-Sun");
        AssertDeadline("2026-03-29 03:00 +02:00", calendar, "2026-03-29 02:30", 0);
        AssertDeadline("2026-10-25 02:30 +02:00", calendar, "2026-10-25 02:30", 0);
        AssertDeadline("2026-03-08 03:00 -07:00", new("America/Vancouver", "Mon-Sun"), "2026-03-08 02:30", 0);
        // A Utc value says which pass is meant.
        Assert.Equal(new(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1)),
            calendar.CalculateDeadline(new(2026, 10, 25, 1, 30, 0, DateTimeKind.Utc), TimeSpan.Zero));
    }

    [Fact]
    public void UtcAndLocalStartsNameTheSameMoment()
    {
        var calendar = new BusinessCalendar("America/New_York", Office);
        var utc = new DateTime(2026, 3, 2, 21, 30, 0, DateTimeKind.Utc); // 16:30 in New York.
        var expected = new DateTimeOffset(2026, 3, 3, 9, 30, 0, TimeSpan.FromHours(-5));
        Assert.Equal(expected, calendar.CalculateDeadline(utc, TimeSpan.FromHours(1)));
        Assert.Equal(expected, calendar.CalculateDeadline(utc.ToLocalTime(), TimeSpan.FromHours(1)));
        Assert.True(calendar.IsWithinBusinessHours(utc));
        Assert.True(calendar.IsWithinBusinessHours(utc.ToLocalTime()));
        Assert.False(calendar.IsWithinBusinessHours(utc.AddMinutes(30)));
    }

    [Fact]
    public void TheDeadlineIsExactToTheTick()
    {
        var calendar = new BusinessCalendar("UTC", Office);
        var start = new DateTime(2026, 3, 2, 16, 59, 59).AddTicks(1);
        Assert.Equal(new DateTime(2026, 3, 3, 9, 0, 0).AddTicks(2),
            calendar.CalculateDeadline(start, TimeSpan.FromSeconds(1).Add(TimeSpan.FromTicks(1))).DateTime);
    }

    [Fact]
    public void ANegativeDurationIsAnError() => Assert.StartsWith("The duration must not be negative.",
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new BusinessCalendar("UTC", Office).CalculateDeadline(new(2026, 3, 2), TimeSpan.FromTicks(-1))).Message);

    [Fact]
    public void AnAbsurdDurationEndsTheSearch() =>
        Assert.Throws<InvalidOperationException>(
            () => new BusinessCalendar("UTC", Office).CalculateDeadline(new(2026, 3, 2), TimeSpan.FromDays(36_525)));

    private static void AssertDeadline(string expected, BusinessCalendar calendar, string start, double hours)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var deadline = calendar.CalculateDeadline(DateTime.ParseExact(start, "yyyy-MM-dd HH:mm", culture), TimeSpan.FromHours(hours));
        Assert.Equal(expected, deadline.ToString("yyyy-MM-dd HH:mm zzz", culture));
    }
}
