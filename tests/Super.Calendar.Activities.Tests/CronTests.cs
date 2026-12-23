using System.Globalization;
using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class CronTests
{
    private static readonly BusinessCalendar Berlin = new("Europe/Berlin", "Mon-Fri 09:00-17:00",
        [new(2026, 12, 25), new(2027, 1, 1)]);

    [Theory]
    [InlineData("0 9 * * MON-FRI", "2026-12-24 09:00", "2026-12-25 09:00 +01:00")] // Always later than the start.
    [InlineData("0 9 * * 1-5", "2026-12-25 09:00", "2026-12-28 09:00 +01:00")]
    [InlineData("0 30 8 ? * MON-FRI", "2026-12-24 08:29", "2026-12-24 08:30 +01:00")] // Six fields start with seconds.
    [InlineData("15 30 8 * * MON#2", "2026-12-24 00:00", "2027-01-11 08:30 +01:00")]
    [InlineData("0 0 9 1 * ?", "2026-12-24 00:00", "2027-01-01 09:00 +01:00")]
    [InlineData("0 18 L * *", "2026-12-24 00:00", "2026-12-31 18:00 +01:00")]
    [InlineData("@daily", "2026-12-24 12:00", "2026-12-25 00:00 +01:00")]
    [InlineData("0 9 1 * MON", "2026-12-24 00:00", "2027-02-01 09:00 +01:00")] // Both day fields must match.
    [InlineData("0 0 29 2 *", "2026-12-24 00:00", "2028-02-29 00:00 +01:00")]
    public void FindsTheNextMatchInTheCalendarTimeZone(string expression, string after, string expected) =>
        AssertNext(expected, Berlin, expression, after);

    // The clock skips 02:00 to 03:00 on 29 March and repeats that hour on 25 October.
    [Theory]
    [InlineData("30 2 * * *", "2026-03-28 12:00", "2026-03-29 03:00 +02:00")] // A skipped match runs right after the gap.
    [InlineData("30 2 * * *", "2026-03-29 03:00", "2026-03-30 02:30 +02:00")]
    [InlineData("30 2 * * *", "2026-10-24 12:00", "2026-10-25 02:30 +02:00")] // A fixed time matches the first pass only.
    [InlineData("30 2 * * *", "2026-10-25 02:30", "2026-10-26 02:30 +01:00")]
    [InlineData("*/30 2 * * *", "2026-10-25 02:30", "2026-10-25 02:00 +01:00")] // An interval matches in both passes.
    public void ClockChangesFollowTheDocumentedRules(string expression, string after, string expected) =>
        AssertNext(expected, Berlin, expression, after);

    // In 2026 Vancouver skipped an hour and kept its summer time. .NET and Cronos miss that this hour does not exist.
    [Theory]
    [InlineData("30 2 * * *", "2026-03-07 12:00", "2026-03-08 03:00 -07:00")]
    [InlineData("30 2 * * *", "2026-03-08 03:00", "2026-03-09 02:30 -07:00")]
    [InlineData("*/30 * * * *", "2026-03-08 01:30", "2026-03-08 03:00 -07:00")]
    public void ASkippedHourIsFoundEvenIfTheZoneChangesItsStandardTime(string expression, string after, string expected) =>
        AssertNext(expected, new("America/Vancouver", "Mon-Sun"), expression, after);

    [Theory]
    [InlineData("0 9 * * *", "2026-12-24 09:00", "2026-12-28 09:00 +01:00")] // Skips Christmas and the weekend.
    [InlineData("0 18 * * *", "2026-12-24 12:00", "2026-12-24 18:00 +01:00")] // Business hours do not matter.
    [InlineData("0 9 1 * *", "2026-12-24 00:00", "2027-02-01 09:00 +01:00")] // 1 January is a holiday. The month is skipped.
    [InlineData("0 0 * * *", "2026-12-24 12:00", "2026-12-28 00:00 +01:00")]
    [InlineData("* * * * * *", "2026-12-24 23:59", "2026-12-24 23:59 +01:00")]
    public void BusinessDaysOnlySkipsMatchesOnHolidaysAndDaysOff(string expression, string after, string expected) =>
        AssertNext(expected, Berlin, expression, after, businessDaysOnly: true);

    [Fact]
    public void MidnightOnABusinessDayCountsEvenIfTheClockSkipsIt() =>
        // Clocks in Beirut jump from 00:00 to 01:00 on Sunday 29 March 2026.
        AssertNext("2026-03-29 01:00 +03:00", new("Asia/Beirut", "Sun-Thu 08:00-16:00"), "0 0 * * *", "2026-03-27 12:00", businessDaysOnly: true);

    // Cronos 0.13 alone finds nothing for 7-1/2.
    [Fact]
    public void WeekdayRangesWithAStepCountFromTheirFirstDay()
    {
        var calendar = new BusinessCalendar("UTC", "Sun-Sat");
        var start = new DateTime(2026, 11, 1); // A Sunday.
        for (int first = 0; first <= 7; first++)
        for (int last = 0; last <= 7; last++)
        for (int step = 1; step <= 7; step++)
        {
            // Sunday is 0 and 7. A range can continue over the end of the week.
            int length = first == 0 && last == 7 ? 6 : (last - first + 7) % 7;
            var expected = Enumerable.Range(0, length / step + 1).Select(i => (first + i * step) % 7).Order();
            var days = new List<int>();
            for (var next = calendar.GetNextOccurrence($"0 9 * * {first}-{last}/{step}", start); next < start.AddDays(7);
                 next = calendar.GetNextOccurrence($"0 9 * * {first}-{last}/{step}", next.DateTime))
                days.Add((int)next.DayOfWeek);
            Assert.Equal((first, last, step, string.Join(",", expected)), (first, last, step, string.Join(",", days)));
        }
        AssertNext("2026-11-01 09:00 +00:00", calendar, "0 9 * * 3,7-1/2", "2026-11-01 00:00");
        AssertNext("2026-11-08 09:00 +00:00", calendar, "0  9\t* * 7#2", "2026-11-01 00:00");
    }

    [Theory]
    [InlineData("0 9 30 2 *", false)] // 30 February.
    [InlineData("0 9 * * SUN", true)] // Sunday is never a business day here.
    public void AnExpressionWithoutAMatchIsAnError(string expression, bool businessDaysOnly) =>
        Assert.StartsWith("The search ended after 100 years", Assert.Throws<InvalidOperationException>(
            () => Berlin.GetNextOccurrence(expression, new(2026, 12, 24), businessDaysOnly)).Message);

    [Fact]
    public void AMatchInMoreThan100YearsIsAnError()
    {
        // 29 February is a Monday in these years and then in 2140.
        var calendar = new BusinessCalendar("UTC", "Mon-Fri", [new(2044, 2, 29), new(2072, 2, 29), new(2112, 2, 29)]);
        Assert.Throws<InvalidOperationException>(
            () => calendar.GetNextOccurrence("0 9 29 2 MON", new(2026, 12, 24), businessDaysOnly: true));
    }

    [Theory]
    [InlineData(null, "Set an expression")]
    [InlineData("  ", "Set an expression")]
    [InlineData("0 9 * *", "")]
    [InlineData("0 25 * * *", "Hours:")]
    [InlineData("0 9 * * MONDAY", "")]
    [InlineData("H 9 * * *", "The random value H is not supported.")]
    [InlineData("0 30 8 ? * 2-6", "With six fields, name the days of the week")] // Monday to Friday in Orchestrator.
    [InlineData("0 30 8 ? * MON/2", "With six fields, name the days of the week")]
    [InlineData("0 30 8 ? * 6L", "With six fields, name the days of the week")]
    [InlineData("0 0 9 1 * ? 2027", "The optional year field of Orchestrator is not supported.")]
    public void AnUnclearExpressionIsAnError(string? expression, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => Berlin.GetNextOccurrence(expression!, new(2026, 12, 24)));
        Assert.StartsWith("The cron expression is not valid. ", error.Message);
        Assert.Contains(problem, error.Message);
    }

    // Without a limit, a list this long overflows the stack in Cronos 0.13 and ends the process.
    [Fact]
    public void AVeryLongExpressionIsRefusedBeforeParsing() =>
        Assert.Contains("longer than 256 characters", Assert.Throws<ArgumentException>(() => Berlin.GetNextOccurrence(
            $"{string.Join(',', Enumerable.Repeat("1", 200_000))} * * * *", new(2026, 12, 24))).Message);

    private static void AssertNext(string expected, BusinessCalendar calendar, string expression, string after, bool businessDaysOnly = false)
    {
        var start = DateTime.ParseExact(after, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var next = calendar.GetNextOccurrence(expression, start, businessDaysOnly);
        Assert.Equal(expected, next.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
    }
}
