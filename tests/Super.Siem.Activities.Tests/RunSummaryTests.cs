using System.Activities;
using System.Text.Json;
using Super.Diagnostics.Activities;
using Super.Extensions;
using UiPath.Core.Activities;
using Xunit;

namespace Super.Siem.Activities.Tests;

/// <summary>The forwarder sends its last events when the run ends. The run summary has to count them.</summary>
public sealed class RunSummaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSummaryCountsTheLastSecurityEvents(bool registered)
    {
        var target = new Destination { Error = new IOException("synthetic") };
        using var sink = new Records();
        Run(target, sink, registered, TimeSpan.FromSeconds(10));

        // The summary is the last event of the run, and nothing changes the counters of the forwarder after it.
        Assert.Equal(TelemetrySchema.Prefix + "job.summary", sink.Names[^1]);
        Assert.Equal(registered ? 4 : 1, sink.Names.Count);
        using var json = JsonDocument.Parse(sink.Summary!);
        var reported = json.RootElement.GetProperty("health"u8).GetProperty("sinks"u8).EnumerateArray().Select(item => (
            item.GetProperty("name"u8).GetString(), item.GetProperty("accepted"u8).GetInt64(), item.GetProperty("failed"u8).GetInt64())).ToArray();
        Assert.Equal([.. registered ? [("Records", 3, 0)] : Array.Empty<(string?, long, long)>(), ("Target", 3, 3)], reported);
        var status = sink.Status.Sinks.Single(item => item.Name == "Target");
        Assert.Equal((3, 3, 0), (status.Accepted, status.Failed, status.Dropped));
    }

    [Fact]
    public void ADeadDestinationHoldsTheJobForOneDrainTimeoutOnly()
    {
        using var sink = new Records();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Run(new Destination { Delay = Timeout.InfiniteTimeSpan }, sink, registered: false, TimeSpan.FromMilliseconds(1500));
        Assert.InRange(clock.ElapsedMilliseconds, 1400, 2900);
        Assert.NotNull(sink.Summary);
    }

    private static void Run(Destination target, Records sink, bool registered, TimeSpan drain)
    {
        using var job = new RobotJob();
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, RegisteredSinks = registered,
            Destinations = [new(() => new(target, new() { DiagnosticName = "Target", MaxRetries = 0, BatchDelay = TimeSpan.Zero, DrainTimeout = drain }))]
        });
        Assert.Null(job.Run(new StartProcess(), new RunSummaryExtension(), forwarder, sink));
    }

    private sealed class Destination : ISink
    {
        internal Exception? Error { get; init; }
        internal TimeSpan Delay { get; init; }

        public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            await Task.Delay(Delay, cancellationToken);
            if (Error != null) throw Error;
        }
    }

    private sealed class Records : IActivityExtension, IRunRecordSink, ISink, IDisposable
    {
        private readonly SinkPipeline _queue;
        private ExtensionDispatchTrackingParticipant? _owner;
        internal Records() => _queue = new(this, new() { DiagnosticName = "Records" });
        internal List<string> Names { get; } = [];
        internal string? Summary { get; private set; }
        internal SuperStatus Status => _owner!.Configuration!.Health.Snapshot(_owner.Configuration);
        public string Name => "Records";
        public bool AppliesTo(Activity activity) => false;

        public void EnqueueRecord(SinkEvent record)
        {
            _owner = RuntimeScope.Dispatcher;
            Names.Add(record.Name);
            Summary = record.Properties["Record"];
            _queue.TryEnqueueExplicit(record);
        }

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void Dispose() => _queue.Dispose();
    }
}
