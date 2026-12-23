using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class BusinessHoursTests
{
    // 2026-03-02 is a Monday.
    [Theory]
    [InlineData("Mon-Fri 09:00-17:00", "02 09:00, 06 16:59", "02 08:59, 02 17:00, 07 10:00")]
    [InlineData("Mon-Thu 08:00-12:00, 13:00-17:00; Fri 08:00-14:00", "02 11:59, 02 13:00, 06 13:59", "02 12:30, 06 14:00")]
    [InlineData("mon,WED,friday 9:00-10:00", "02 09:30, 04 09:30, 06 09:30", "03 09:30, 05 09:30")]
    [InlineData("Sat-Mon 09:00-10:00", "02 09:30, 07 09:30, 08 09:30", "03 09:30, 06 09:30")] // Runs over the end of the week.
    [InlineData("Mo-Mo 09:00-10:00;", "02 09:30", "03 09:30, 08 09:30")]
    [InlineData("Mon-Fri", "02 00:00, 06 23:59", "07 00:00, 08 12:00")] // Days without hours are open around the clock.
    [InlineData("Mon-Sun 00:00-24:00", "02 00:00, 08 23:59", "")]
    [InlineData("Mon 09:00-12:00; Mon 12:00-15:00; Tue", "02 12:00, 02 14:59, 03 00:00", "02 15:00")] // Rules add up.
    [InlineData("Fri 22:00-06:00", "06 22:00, 07 05:59", "06 05:00, 06 21:59, 07 06:00, 07 22:00")] // Ends on Saturday.
    [InlineData("Sun 22:00-06:00", "08 23:00, 02 05:00", "02 06:00, 08 05:00")] // Ends on Monday.
    public void HoursCoverTheirDaysAndExcludeTheClosingTime(string hours, string open, string closed)
    {
        var calendar = new BusinessCalendar("Europe/Berlin", hours);
        Assert.All(Times(open), time => Assert.True(calendar.IsWithinBusinessHours(time), $"{time} should be open"));
        Assert.All(Times(closed), time => Assert.False(calendar.IsWithinBusinessHours(time), $"{time} should be closed"));
    }

    [Theory]
    [InlineData("", "have no working day")]
    [InlineData(" ; ", "have no working day")]
    [InlineData("Mon 09:00-12:00, 11:00-13:00", "overlap on Monday")]
    [InlineData("Mon 09:00-12:00; Mon-Fri 09:00-12:00", "overlap on Monday")]
    [InlineData("Tue 22:00-06:00; Wed 05:00-10:00", "overlap on Tuesday")]
    [InlineData("Sat 22:00-06:00; Sun 05:00-10:00", "overlap on Saturday")] // Sunday is the first day of the week in .NET.
    [InlineData("Mon-Fri 09:00", "contain the unknown time '09:00'")]
    [InlineData("Mon-Fri 09:00-", "contain the unknown time '09:00-'")]
    [InlineData("Mon-Fri 24:00-06:00", "contain the unknown time '24:00-06:00'")]
    [InlineData("Mon-Fri 09:00-25:00", "contain the unknown time '09:00-25:00'")]
    [InlineData("Mon-Fri 9am-5pm", "contain the unknown time '9am-5pm'")]
    [InlineData("Montag 09:00-17:00", "contain the unknown day 'Montag'")]
    [InlineData("T 09:00-17:00", "contain the unknown day 'T'")]
    [InlineData("Mon--Fri 09:00-17:00", "contain the unknown days 'Mon--Fri'")]
    [InlineData("09:00-17:00", "contain the unknown day ''")]
    public void UnclearHoursAreAnErrorThatShowsTheText(string hours, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => new BusinessCalendar("UTC", hours));
        Assert.StartsWith($"The business hours '{hours}' {problem}. Write them like 'Mon-Fri 09:00-17:00; Sat 10:00-14:00'.", error.Message);
        Assert.Equal("businessHours", error.ParamName);
    }

    [Fact]
    public void MissingHoursAreAnError() =>
        Assert.Throws<ArgumentException>(() => new BusinessCalendar("UTC", null!));

    [Fact]
    public void AShiftBelongsToTheDayItStartsOn()
    {
        const string Nights = "Mon-Fri 22:00-06:00";
        var fridayOff = new BusinessCalendar("Europe/Berlin", Nights, [new(2026, 3, 6)]);
        Assert.True(fridayOff.IsWithinBusinessHours(new(2026, 3, 6, 5, 0, 0))); // Thursday's shift.
        Assert.False(fridayOff.IsWithinBusinessHours(new(2026, 3, 6, 23, 0, 0)));
        Assert.False(fridayOff.IsWithinBusinessHours(new(2026, 3, 7, 2, 0, 0)));

        var saturdayOff = new BusinessCalendar("Europe/Berlin", Nights, [new(2026, 3, 7)]);
        Assert.True(saturdayOff.IsWithinBusinessHours(new(2026, 3, 7, 2, 0, 0))); // Friday's shift.
    }

    private static IEnumerable<DateTime> Times(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(time =>
        DateTime.ParseExact("2026-03-" + time.Trim(), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
}
