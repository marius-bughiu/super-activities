using System.Security;
using TimeZoneConverter;

namespace Super.Calendar.Activities;

/// <summary>Finds time zones and maps clock times to moments. Never uses the time zone of the machine.</summary>
internal static class TimeZones
{
    internal static TimeZoneInfo Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Set a time zone, such as Europe/Berlin.", "timeZone");
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        // On Linux an incomplete ID such as "Europe" is a folder, which .NET reports as a missing permission.
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or SecurityException)
        {
            // .NET needs culture data to translate Windows IDs on Linux and IANA IDs on Windows.
            // TimeZoneConverter has its own table. Its first call reads every zone of the system.
            return TZConvert.TryGetTimeZoneInfo(id, out var zone) ? zone : throw new ArgumentException(
                $"Time zone '{id}' was not found. Use an IANA ID such as Europe/Berlin or a Windows ID such as " +
                "'W. Europe Standard Time'. On Linux, check that the tzdata package is installed.", "timeZone", error);
        }
    }

    /// <summary>
    /// Returns the moment when a clock in the zone shows a time. A skipped time moves to the end of the gap.
    /// A repeated time means its first pass, or the second one on request.
    /// </summary>
    internal static DateTimeOffset At(TimeZoneInfo zone, DateTime clock, bool secondPass = false)
    {
        // Tries the offsets from before and after a possible change. IsInvalidTime and IsAmbiguousTime of .NET are
        // not enough. They miss years in which a zone also changes its standard time, such as Vancouver in 2026.
        var utc = DateTime.SpecifyKind(clock, DateTimeKind.Utc);
        TimeSpan before = zone.GetUtcOffset(utc.AddDays(-1)), after = zone.GetUtcOffset(utc.AddDays(1));
        while (true)
        {
            foreach (var offset in secondPass ? new[] { after, before } : new[] { before, after })
            {
                var moment = new DateTimeOffset(clock, offset);
                if (zone.GetUtcOffset(moment) == offset) return moment;
            }
            // No clock shows a skipped time. Go on to the next full minute until the gap ends.
            clock = clock.AddTicks(TimeSpan.TicksPerMinute - clock.Ticks % TimeSpan.TicksPerMinute);
        }
    }
}
