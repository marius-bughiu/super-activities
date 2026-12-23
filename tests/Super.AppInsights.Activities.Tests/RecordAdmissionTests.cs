using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class RecordAdmissionTests
{
    [Fact]
    public void RecordAdmissionReflectsDormantDisabledAndClosedSenders()
    {
        var record = new SinkEvent(TelemetrySchema.Prefix + "diagnostics.flight",
            new Dictionary<string, string> { ["Record"] = "{}" });
        using var events = new RecordingSink();
        using var dormant = new AppInsightsActivityExtension(new AppInsightsSettings());
        using var disabled = new AppInsightsActivityExtension(new AppInsightsSettings { Enabled = false }, events);
        Assert.False(((IRunRecordSink)dormant).TryEnqueueRecord(record));
        Assert.False(((IRunRecordSink)disabled).TryEnqueueRecord(record));

        using var active = new AppInsightsActivityExtension(new AppInsightsSettings(), events);
        IRunRecordSink sink = active;
        Assert.True(sink.TryEnqueueRecord(record));
        sink.EnqueueRecord(record);
        active.Dispose();
        Assert.False(sink.TryEnqueueRecord(record));
        Assert.Equal(2, events.Sent.Count);
        Assert.All(events.Sent, sent => Assert.Equal(record.Name, sent.Name));
    }
}
