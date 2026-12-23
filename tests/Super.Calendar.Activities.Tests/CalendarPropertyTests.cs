using Xunit;

namespace Super.Calendar.Activities.Tests;

/// <summary>Checks rules that must hold for every calendar on many random ones. The seed keeps failures repeatable.</summary>
public sealed class CalendarPropertyTests
{
    private static readonly string[] Zones =
        ["Europe/Berlin", "America/New_York", "Asia/Kolkata", "Australia/Lord_Howe", "America/St_Johns", "UTC"];

    // No edge lies in an hour that a clock change skips or repeats. DeadlineTests covers those.
    private static readonly string[] Hours =
        ["09:00-17:00", "08:30-12:00, 13:00-17:15", "22:00-06:00", "06:00-14:00, 14:00-22:00", "05:00-05:00", "18:00-24:00"];

    [Fact]
    public void AddingAndThenCountingBusinessDaysGivesTheSameNumber() => Repeat(2000, (random, calendar) =>
    {
        var start = RandomDay(random);
        int days = random.Next(-300, 301), more = random.Next(0, 100) * Math.Sign(days);
        var end = calendar.AddBusinessDays(start, days);
        Assert.Equal(days, calendar.CountBusinessDays(start, end));
        Assert.Equal(calendar.AddBusinessDays(start, days + more), calendar.AddBusinessDays(end, more));
        Assert.True(days == 0 || calendar.IsBusinessDay(end));
        if (calendar.IsBusinessDay(start)) Assert.Equal(start, calendar.AddBusinessDays(end, -days));
        Assert.Equal(calendar.AddBusinessDays(start, 1), calendar.GetNextBusinessDay(start));
    });

    // The expected value needs no interval arithmetic. It reads the clock once per minute.
    [Fact]
    public void DeadlineMatchesAClockThatCountsBusinessMinutes() => Repeat(300, (random, calendar) =>
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZone);
        var changes = new DateTime[] { new(2026, 3, 27), new(2026, 10, 23), new(2026, 3, 6), new(2026, 10, 30), new(2026, 4, 3), new(2026, 10, 2) };
        var start = DateTime.SpecifyKind(changes[random.Next(changes.Length)], DateTimeKind.Utc).AddMinutes(random.Next(4 * 24 * 60));
        int minutes = random.Next(0, 20 * 60);

        var now = start;
        for (int counted = 0; ; now = now.AddMinutes(1))
        {
            if (counted == minutes && counted > 0) break;
            bool open = IsOpen(calendar, TimeZoneInfo.ConvertTimeFromUtc(now, zone));
            Assert.Equal(open, calendar.IsWithinBusinessHours(now));
            if (open && minutes == 0) break;
            if (open) counted++;
        }
        var deadline = calendar.CalculateDeadline(start, TimeSpan.FromMinutes(minutes));
        Assert.Equal(now, deadline.UtcDateTime);
        Assert.Equal(zone.GetUtcOffset(deadline), deadline.Offset);
        // Adding the time in two steps gives the same deadline.
        int half = minutes / 2;
        if (half > 0)
            Assert.Equal(deadline, calendar.CalculateDeadline(
                calendar.CalculateDeadline(start, TimeSpan.FromMinutes(half)).UtcDateTime, TimeSpan.FromMinutes(minutes - half)));
    });

    private static bool IsOpen(BusinessCalendar calendar, DateTime clock) =>
        calendar.BusinessHours[calendar.BusinessHours.IndexOf(' ')..].Split(',').Any(hours =>
        {
            var edges = hours.Split('-').Select(edge => edge.Trim() == "24:00" ? 24 * 60 : (int)TimeSpan.Parse(edge).TotalMinutes).ToArray();
            int time = (int)clock.TimeOfDay.TotalMinutes, open = edges[0], close = edges[1];
            if (close > open) return calendar.IsBusinessDay(clock.Date) && time >= open && time < close;
            // The part after midnight belongs to the day before.
            return calendar.IsBusinessDay(clock.Date) && time >= open || calendar.IsBusinessDay(clock.Date.AddDays(-1)) && time < close;
        });

    private static void Repeat(int times, Action<Random, BusinessCalendar> check)
    {
        for (int seed = 0; seed < times; seed++)
        {
            var random = new Random(seed);
            string[] names = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
            var days = names.Where(_ => random.Next(7) < 5).DefaultIfEmpty("Wed");
            var calendar = new BusinessCalendar(Zones[random.Next(Zones.Length)],
                $"{string.Join(',', days)} {Hours[random.Next(Hours.Length)]}",
                Enumerable.Range(0, random.Next(60)).Select(_ => RandomDay(random)));
            try { check(random, calendar); }
            catch (Exception error) { throw new InvalidOperationException($"Seed {seed}: {calendar}", error); }
        }
    }

    private static DateTime RandomDay(Random random) => new DateTime(2026, 1, 1).AddDays(random.Next(365));
}
