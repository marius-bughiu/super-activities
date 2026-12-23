using Xunit;

namespace Super.Calendar.Activities.Tests;

public sealed class TimeZoneTests
{
    // .NET's own check for skipped times misses zones that also change their standard time, such as Vancouver in 2026.
    // Cronos relies on that check and then returns the same match again and again.
    [Fact]
    public void ClockRulesHoldInEveryTimeZoneOfTheMachine()
    {
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            var calendar = new BusinessCalendar(zone.Id, "Mon-Sun");
            var match = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (var clock = new DateTime(2026, 1, 1, 2, 30, 0); clock.Year == 2026; clock = clock.AddDays(1))
            {
                var moment = calendar.CalculateDeadline(clock, TimeSpan.Zero);
                Assert.True(zone.GetUtcOffset(moment) == moment.Offset, $"{zone.Id} has another offset than {moment:O}");
                // Only a skipped time moves, and only to the end of the gap.
                Assert.True(moment.DateTime == clock || zone.GetUtcOffset(moment.AddMinutes(-1)) != moment.Offset,
                    $"{zone.Id} moves {clock:O} to {moment:O}");

                var next = calendar.GetNextOccurrence("30 2 * * *", match.UtcDateTime);
                Assert.True(next > match && zone.GetUtcOffset(next) == next.Offset, $"{zone.Id} goes from {match:O} to {next:O}");
                match = next;

                // Midnight UTC is a moment as well. In zones west of Greenwich it belongs to the day before.
                var midnight = DateTime.SpecifyKind(clock.Date, DateTimeKind.Utc);
                Assert.True(calendar.AddBusinessDays(midnight, 0) == TimeZoneInfo.ConvertTimeFromUtc(midnight, zone).Date,
                    $"{zone.Id} has another date at {midnight:O}");
            }
            // One match on each of the 365 days.
            Assert.InRange(match, new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero), new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        }
    }

    [Theory]
    [InlineData("Europe/Berlin")]
    [InlineData("W. Europe Standard Time")]
    [InlineData("europe/berlin")] // File names on Linux are case-sensitive.
    [InlineData("w. europe standard time")]
    public void IanaAndWindowsIdsNameTheSameZone(string id) => Assert.Equal(new(2026, 7, 1, 12, 0, 0, TimeSpan.FromHours(2)),
        new BusinessCalendar(id, "Mon-Sun").CalculateDeadline(new(2026, 7, 1, 12, 0, 0), TimeSpan.Zero));

    [Theory]
    [InlineData(null, "Set a time zone, such as Europe/Berlin.")]
    [InlineData(" ", "Set a time zone, such as Europe/Berlin.")]
    [InlineData("Mars/Olympus", "Time zone 'Mars/Olympus' was not found.")]
    [InlineData("Europe", "Time zone 'Europe' was not found.")] // A folder of the Linux time zone files.
    [InlineData("zone.tab", "Time zone 'zone.tab' was not found.")] // Another file next to them.
    public void AnUnknownIdIsAnErrorThatShowsIt(string? id, string problem)
    {
        var error = Assert.Throws<ArgumentException>(() => new BusinessCalendar(id!, "Mon-Fri"));
        Assert.StartsWith(problem, error.Message);
        Assert.Equal("timeZone", error.ParamName);
    }

    [Fact]
    public void AVeryLongIdIsUnknown() => Assert.Contains("was not found.",
        Assert.Throws<ArgumentException>(() => new BusinessCalendar(new string('x', 5000), "Mon-Fri")).Message);
}
