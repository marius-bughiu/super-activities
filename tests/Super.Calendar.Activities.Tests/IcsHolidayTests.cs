using System.Globalization;
using Xunit;

namespace Super.Calendar.Activities.Tests;

/// <summary>Reads synthetic files with the shapes that common calendar programs and public feeds write.</summary>
public sealed class IcsHolidayTests
{
    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261225", "2026-12-25")] // One day without an end.
    [InlineData("DTSTART;VALUE=DATE:20261225|DTEND;VALUE=DATE:20261226", "2026-12-25")] // The end does not count.
    [InlineData("DTSTART;VALUE=DATE:20261225|DTEND;VALUE=DATE:20261225", "2026-12-25")]
    [InlineData("DTSTART;VALUE=DATE:20261224|DTEND;VALUE=DATE:20261227", "2026-12-24, 2026-12-25, 2026-12-26")]
    [InlineData("DTSTART;VALUE=DATE:20261231|DURATION:P2D", "2026-12-31, 2027-01-01")]
    [InlineData("DTSTART;VALUE=DATE:20261228|DURATION:P1W", "2026-12-28, 2026-12-29, 2026-12-30, 2026-12-31, 2027-01-01, 2027-01-02, 2027-01-03")]
    [InlineData("DTSTART;TZID=\"W. Europe; Berlin: +1\":20261225T000000|DTEND;TZID=Berlin:20261226T000000", "2026-12-25")] // Outlook.
    [InlineData("dtstart:20261225|status:confirmed|transp:TRANSPARENT", "2026-12-25")]
    [InlineData("DTSTART:20261225|RDATE;VALUE=DATE:20270101,20270501", "2026-12-25, 2027-01-01, 2027-05-01")]
    public void WholeDayEventsBecomeDates(string properties, string expected) => AssertDates(expected, Event(properties));

    [Theory]
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;UNTIL=20261225", "2024-12-25, 2025-12-25, 2026-12-25")] // UNTIL counts.
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=3", "2024-12-25, 2025-12-25, 2026-12-25")] // The start counts.
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=1", "2024-12-25")]
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;BYMONTH=12,12;COUNT=3", "2024-12-25, 2025-12-25, 2026-12-25")] // Written twice, but one day.
    [InlineData("DTSTART:20250704|RRULE:FREQ=YEARLY;BYMONTH=4,7;BYDAY=1FR;UNTIL=20260410", "2025-07-04, 2026-04-03")] // Ends before July.
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;INTERVAL=2;COUNT=3", "2024-12-25, 2026-12-25, 2028-12-25")]
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;BYMONTHDAY=25;BYMONTH=12;WKST=SU;COUNT=2;", "2024-12-25, 2025-12-25")] // Outlook.
    [InlineData("DTSTART:20240229|RRULE:FREQ=YEARLY;COUNT=3", "2024-02-29, 2028-02-29, 2032-02-29")] // Leap years only.
    [InlineData("DTSTART:20240119|RRULE:FREQ=YEARLY;COUNT=3;BYDAY=3FR;BYMONTH=1", "2024-01-19, 2025-01-17, 2026-01-16")]
    [InlineData("DTSTART:20241128|RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=4TH;COUNT=3", "2024-11-28, 2025-11-27, 2026-11-26")]
    [InlineData("DTSTART:20240527|RRULE:FREQ=YEARLY;BYMONTH=5;BYDAY=-1MO;COUNT=3", "2024-05-27, 2025-05-26, 2026-05-25")]
    [InlineData("DTSTART:20241128|RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=TH;BYMONTHDAY=22,23,24,25,26,27,28;COUNT=2", "2024-11-28, 2025-11-27")]
    [InlineData("DTSTART:20240131|RRULE:FREQ=YEARLY;BYMONTH=2,1;BYMONTHDAY=-1;COUNT=4", "2024-01-31, 2024-02-29, 2025-01-31, 2025-02-28")]
    [InlineData("DTSTART:20241224|DTEND:20241227|RRULE:FREQ=YEARLY;COUNT=2", "2024-12-24, 2024-12-25, 2024-12-26, 2025-12-24, 2025-12-25, 2025-12-26")]
    [InlineData("DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=4|EXDATE;VALUE=DATE:20251225,20261225", "2024-12-25, 2027-12-25")]
    [InlineData("DTSTART:20241225|RDATE:20241226|EXDATE:20241225", "2024-12-26")]
    public void YearlyRulesRepeat(string properties, string expected) => AssertDates(expected, Event(properties));

    [Fact]
    public void ARuleWithoutAnEndRepeatsUntil2100()
    {
        var dates = HolidayReader.ReadText(File(Event("DTSTART:20241003|RRULE:FREQ=YEARLY")));
        Assert.Equal(Enumerable.Range(2024, 77).Select(year => new DateTime(year, 10, 3)), dates.Order());
        // Every Monday of every year. No date may go missing without an error.
        dates = HolidayReader.ReadText(File(Event("DTSTART:20240101|RRULE:FREQ=YEARLY;BYDAY=MO;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12")));
        Assert.Equal((new DateTime(2100, 12, 27) - new DateTime(2024, 1, 1)).Days / 7 + 1, dates.Length);
    }

    [Theory]
    [InlineData("COUNT=3", "2099-12-25, 2100-12-25, 2101-12-25")]
    [InlineData("UNTIL=21021231", "2099-12-25, 2100-12-25, 2101-12-25, 2102-12-25")]
    [InlineData("UNTIL=99991231", "2099-12-25, 2100-12-25")] // What some programs write for no end.
    public void ARuleWithAnEndRepeatsUntilThen(string end, string expected) =>
        AssertDates(expected, Event("DTSTART:20991225|RRULE:FREQ=YEARLY;" + end));

    [Fact]
    public void AChangedOrCancelledDayReplacesTheRepeatedOne()
    {
        AssertDates("2024-12-25, 2025-12-26, 2027-12-25",
            Event("UID:a|DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=4"),
            Event("UID:a|RECURRENCE-ID;VALUE=DATE:20251225|DTSTART:20251226"),
            Event("UID:a|RECURRENCE-ID:20261225|DTSTART:20261225|STATUS:CANCELLED"));
        // One renamed day keeps its date.
        AssertDates("2024-12-25, 2025-12-25",
            Event("UID:a|DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=2"), Event("UID:a|RECURRENCE-ID:20251225|DTSTART:20251225"));
        // The same day in another event stays.
        AssertDates("2025-12-25, 2025-12-26",
            Event("UID:b|DTSTART:20251225"), Event("UID:a|RECURRENCE-ID:20251225|DTSTART:20251226"));
        AssertDates("2026-12-26", Event("DTSTART:20261225|STATUS:CANCELLED"), Event("DTSTART:20261226"));
        // Some calendars use one UID for all events.
        AssertDates("2026-12-25, 2026-12-26", Event("UID:a|DTSTART:20261225"), Event("UID:a|DTSTART:20261226"));
    }

    [Theory]
    [InlineData("RECURRENCE-ID:20261225|DTSTART:20261228", "RECURRENCE-ID:20261225|DTSTART:20261225|STATUS:CANCELLED",
        "line 12: Another event has the same UID and RECURRENCE-ID.")]
    [InlineData("RECURRENCE-ID:20261225|DTSTART:20261225|STATUS:CANCELLED", "RECURRENCE-ID:20261225|DTSTART:20261228",
        "line 13: Another event has the same UID and RECURRENCE-ID.")]
    [InlineData("RECURRENCE-ID:20261225|DTSTART:20261228", "RECURRENCE-ID:20261225|DTSTART:20261229",
        "line 12: Another event has the same UID and RECURRENCE-ID.")]
    [InlineData("DTSTART:20261225|STATUS:CANCELLED", "RECURRENCE-ID:20271225|DTSTART:20271227",
        "line 7: Two events have the same UID and only one of them is canceled.")]
    public void TwoVersionsOfOneEventAreAnError(string first, string second, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => HolidayReader.ReadText(
            File(Event("UID:a|DTSTART:20241225|RRULE:FREQ=YEARLY;COUNT=4"), Event("UID:a|" + first), Event("UID:a|" + second))));
        Assert.Equal("iCalendar " + problem, error.Message.Split(" (Parameter")[0]);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void FoldedLinesAndOtherComponentsAreRead(string newline)
    {
        string text = string.Join(newline,
            "BEGIN:VCALENDAR", "PRODID:-//Synthetic//Test//EN", "X-WR-CALNAME;VALUE=TEXT:Holidays",
            "BEGIN:VTIMEZONE", "TZID:Berlin", "BEGIN:STANDARD", "DTSTART:19701025T030000",
            "RRULE:FREQ=YEARLY;BYDAY=-1SU;BYMONTH=10", "END:STANDARD", "END:VTIMEZONE",
            "BEGIN:VEVENT", "DTSTAMP;VALUE=DATE:19760401", "SUMMARY;LANGUAGE=en:A long name that contin", " ues here: Christmas",
            "DESCRIPTION:Text with DTSTART:20260101", "\tand a second line", "DTSTA", " RT;VALUE=DATE:2026", "\t1225",
            "BEGIN:VALARM", "TRIGGER:-P1D", "DURATION:PT15M", "END:VALARM", "END:VEVENT", "END:VCALENDAR", "");
        Assert.Equal([new(2026, 12, 25)], HolidayReader.ReadText(text));
    }

    [Fact]
    public void AnEventInsideAnotherOneIsKept() => AssertDates("2026-12-25, 2026-12-26",
        Event("DTSTART:20261225|" + Event("DTSTART:20261226").TrimEnd().Replace('\n', '|') + "|SUMMARY:Christmas"));

    [Theory]
    [InlineData("DTSTART:20261225T090000", "line 4: DTSTART must be a whole day")]
    [InlineData("DTSTART:20261225|DTEND:20261225T120000", "line 5: DTEND must be a whole day")]
    [InlineData("DTSTART:20261325", "line 4: DTSTART must be a whole day")]
    [InlineData("SUMMARY:No date", "line 2: The event has no DTSTART.")]
    [InlineData("DTSTART:20261225|DTEND:20261224", "line 2: The event must last 1 to 366 days.")]
    [InlineData("DTSTART:20261225|DTEND:20291225", "line 2: The event must last 1 to 366 days.")]
    [InlineData("DTSTART:20261225|DURATION:PT8H", "line 5: DURATION must be in whole days or weeks")]
    [InlineData("DTSTART:20261225|DURATION:P0D", "line 2: The event must last 1 to 366 days.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=WEEKLY;COUNT=2", "line 2: The RRULE must be yearly.")]
    [InlineData("DTSTART:20261225|RRULE:COUNT=2", "line 2: The RRULE must be yearly.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYSETPOS=1;BYDAY=MO;BYMONTH=1", "line 2: The RRULE must be yearly.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYDAY=20MO", "line 2: BYDAY in the RRULE must be a day")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYDAY=MO", "It can have")] // Every Monday of the year.
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTHDAY=25", "It can have")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTH=12;BYDAY=XX", "BYDAY in the RRULE must be a day")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTH=13", "BYMONTH in the RRULE must be from 1 to 12.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=0", "BYMONTHDAY in the RRULE must be from -31 to 31.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTH=12;BYDAY=MO", "DTSTART does not match the RRULE.")] // A Friday.
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;BYMONTH=11", "DTSTART does not match the RRULE.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;UNTIL=20261224", "DTSTART does not match the RRULE.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;INTERVAL=1,2", "INTERVAL in the RRULE must be one number.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;COUNT=0", "COUNT in the RRULE must be from 1 to 1000.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;UNTIL=20301225T225959Z", "UNTIL must be a whole day")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;COUNT", "The RRULE cannot be read.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY;COUNT=2;COUNT=3", "The RRULE cannot be read.")]
    [InlineData("DTSTART:20261225|RRULE:FREQ=YEARLY|RRULE:FREQ=YEARLY", "line 6: This use of RRULE is not supported.")]
    [InlineData("DTSTART:20261225|EXRULE:FREQ=YEARLY", "line 5: This use of EXRULE is not supported.")]
    [InlineData("DTSTART:20261225|RECURRENCE-ID;RANGE=THISANDFUTURE:20261225", "This use of RECURRENCE-ID is not supported.")]
    [InlineData("DTSTART:20261225|RDATE;VALUE=PERIOD:20270101T000000Z/P1D", "RDATE must be a whole day")]
    [InlineData("DTSTART:20261225|DTSTART:20261226", "line 5: The event has more than one DTSTART.")]
    [InlineData("DTSTART:20261225|DTEND:20261228|DTEND:20261226", "line 6: The event has more than one DTEND.")]
    [InlineData("DTSTART:20261225|DURATION:P3D|DURATION:P1D", "line 6: The event has more than one DURATION.")]
    [InlineData("DTSTART:20261225|DTEND:20261228|DURATION:P1D", "line 2: The event has both DTEND and DURATION.")]
    [InlineData("DTSTART:20261225|STATUS:CONFIRMED|STATUS:CANCELLED", "line 6: The event has more than one STATUS.")]
    [InlineData("UID:a|UID:b|DTSTART:20261225", "line 5: The event has more than one UID.")]
    [InlineData("UID:a|DTSTART:20261225|RECURRENCE-ID:20261225|RECURRENCE-ID:20271225", "line 7: The event has more than one RECURRENCE-ID.")]
    [InlineData("DTSTART:20261225|RECURRENCE-ID:20261225|STATUS:CANCELLED", "line 2: RECURRENCE-ID needs the UID of the repeating event.")]
    [InlineData("UID:|DTSTART:20261225|RECURRENCE-ID:20261225", "line 2: RECURRENCE-ID needs the UID of the repeating event.")]
    [InlineData("DTSTART:99991231|DURATION:P2D", "line 2: The event ends after the year 9999.")]
    [InlineData("DTSTART:99981231|DURATION:P2D|RRULE:FREQ=YEARLY;COUNT=2", "line 2: The event ends after the year 9999.")]
    [InlineData("A line without a name", "line 4: The line is not an iCalendar property.")]
    public void AnythingThatCouldLoseAHolidayIsAnErrorWithItsLine(string properties, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => HolidayReader.ReadText(File(Event("SUMMARY:x|" + properties))));
        Assert.StartsWith("iCalendar line ", error.Message);
        Assert.Contains(problem, error.Message);
    }

    [Theory]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:20261225\nEND:VEVENT", "line 4: END:VCALENDAR is missing.")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nDTSTART:20261225\nEND:VCALENDAR", "line 4: END:VCALENDAR does not match.")]
    [InlineData("BEGIN:VCALENDAR\nEND:VCALENDAR", "contains no dates")]
    public void AnIncompleteFileIsAnError(string text, string problem) =>
        Assert.Contains(problem, Assert.Throws<ArgumentException>(() => HolidayReader.ReadText(text)).Message);

    [Fact]
    public void AFileThatRepeatsTooOftenEndsQuickly()
    {
        // Without a limit these rules cause more than three billion comparisons.
        string rule = Event("DTSTART:00010101|RRULE:FREQ=YEARLY;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12;BYMONTHDAY=1");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Contains("The events repeat too often.", Assert.Throws<ArgumentException>(
            () => HolidayReader.ReadText(File(Enumerable.Repeat(rule, 4_000).ToArray()))).Message);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 90);
    }

    [Fact]
    public void ARuleThatNamesTheSameDayVeryOftenEndsQuickly()
    {
        // Comparing every day of 2,100 years with all these values would take minutes.
        string days = string.Join(',', Enumerable.Repeat("MO", 160_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var dates = HolidayReader.ReadText(File(Event($"DTSTART:00010101|RRULE:FREQ=YEARLY;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12;BYDAY={days}")));
        Assert.Equal((new DateTime(2100, 12, 27) - new DateTime(1, 1, 1)).Days / 7 + 1, dates.Length);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 90);
    }

    private static void AssertDates(string expected, params string[] events) => Assert.Equal(expected,
        string.Join(", ", HolidayReader.ReadText(File(events)).Order().Select(day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));

    private static string Event(string properties) => $"BEGIN:VEVENT\n{properties.Replace('|', '\n')}\nEND:VEVENT\n";

    private static string File(params string[] events) => $"BEGIN:VCALENDAR\n{string.Concat(events)}END:VCALENDAR\n";
}
