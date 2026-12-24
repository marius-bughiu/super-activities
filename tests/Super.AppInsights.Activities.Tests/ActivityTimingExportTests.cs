using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Globalization;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ActivityTimingExportTests
{
    private static string Connection => $"InstrumentationKey={Guid.NewGuid()}";

    [Fact]
    public void OriginalTimesStayWithTheirOwnEventsAndNeverBecomeDimensions()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        var first = new DateTime(2020, 3, 5, 6, 7, 8, DateTimeKind.Utc).AddTicks(1234567);
        var properties = new Dictionary<string, string> { ["EventTime"] = "user value" };
        sender.TrackEvent("late", properties, first);
        var before = DateTime.UtcNow;
        sender.TrackEvent("explicit", properties);
        var after = DateTime.UtcNow;
        sender.TrackEvent("earlier", properties, first.AddTicks(-1));
        sender.Flush();

        var events = receiver.Events.ToArray();
        Assert.Equal(3, events.Length);
        Assert.Equal(first, events[0].GetProperty("time").GetDateTime());
        Assert.InRange(events[1].GetProperty("time").GetDateTime(), before, after);
        Assert.Equal(first.AddTicks(-1), events[2].GetProperty("time").GetDateTime());
        foreach (var item in events)
        {
            var dimensions = item.GetProperty("data").GetProperty("baseData").GetProperty("properties");
            var property = Assert.Single(dimensions.EnumerateObject());
            Assert.Equal("EventTime", property.Name);
            Assert.Equal("user value", property.Value.GetString());
        }
    }

    [Fact]
    public void QueuedExplicitEventRecordsSubmissionTimeAndPreservesLegacyOverload()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings(), sender);
        var before = DateTime.UtcNow;
        extension.TrackCustomEvent("explicit", null);
        var after = DateTime.UtcNow;
        extension.Flush();
        var submitted = Assert.Single(receiver.Events).GetProperty("time").GetDateTime();
        Assert.InRange(submitted, before, after);

        var legacy = new ExplicitSink();
        using var custom = new AppInsightsActivityExtension(new AppInsightsSettings(), legacy);
        custom.TrackCustomEvent("explicit", null);
        custom.Flush();
        Assert.Equal(1, legacy.Explicit);
        Assert.Equal(0, legacy.Automatic);
    }

    private sealed class ExplicitSink : IAppInsightsEventSink
    {
        public int Explicit, Automatic;
        public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties) => Explicit++;
        public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime) =>
            Automatic++;
        public void Flush() { }
    }

    [Fact]
    public void DelayExportsTheOriginalCompletionTimeAndElapsedMilliseconds()
    {
        using var receiver = new TestIngestion();
        using var sender = new AzureMonitorEventSink(Connection, null, null, receiver.Transport);
        using var extension = new AppInsightsActivityExtension(new AppInsightsSettings { LegacyEvents = true }, sender);
        var target = TimeSpan.FromMilliseconds(500);
        // Timers count whole milliseconds, so the clock of the records can show a little less.
        var least = target - TimeSpan.FromMilliseconds(5);
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            // Compare every export to CoreWF. Only retry the timer if the host itself
            // delivered a sample outside the window, e.g. after a scheduler pause.
            for (int attempt = 1; ; attempt++)
            {
                var delay = new Delay { Duration = target };
                var raw = new Records();
                var invoker = new WorkflowInvoker(delay).UseSuperExtensions(delay, [extension]);
                invoker.Extensions.Add(raw);
                invoker.Invoke(TimeSpan.FromSeconds(15));

                var start = Assert.Single(raw.States, s => s.State == ActivityStates.Executing);
                var end = Assert.Single(raw.States, s => s.State == ActivityStates.Closed);
                var elapsed = end.EventTime - start.EventTime;
                var envelope = receiver.Single("EventData");
                // The dependency shows the same interval.
                var dependency = receiver.Single("RemoteDependencyData");
                Assert.Equal(start.EventTime, dependency.GetProperty("time").GetDateTime());
                Assert.Equal(elapsed, TimeSpan.Parse(dependency.GetProperty("data").GetProperty("baseData")
                    .GetProperty("duration").GetString()!, CultureInfo.InvariantCulture));
                receiver.Events.Clear();
                Assert.Equal(end.EventTime, envelope.GetProperty("time").GetDateTime());
                var data = envelope.GetProperty("data").GetProperty("baseData");
                Assert.Equal("Activity", data.GetProperty("name").GetString());
                var dimensions = data.GetProperty("properties");
                Assert.Equal(end.Activity.InstanceId, dimensions.GetProperty("ActivityInstanceId").GetString());
                var ms = double.Parse(dimensions.GetProperty("DurationMs").GetString()!,
                    NumberStyles.Float, CultureInfo.InvariantCulture);
                Assert.Equal(elapsed.TotalMilliseconds, ms);
                if (attempt < 3 && (elapsed < least || elapsed >= TimeSpan.FromSeconds(1))) continue;
                Assert.True(ms >= least.TotalMilliseconds && ms < 1000, $"Expected a 500 ms Delay, received {ms} ms.");
                return;
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private sealed class Records : TrackingParticipant
    {
        internal List<ActivityStateRecord> States { get; } = [];

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityStateRecord state) States.Add(state);
        }
    }
}
