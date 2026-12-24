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
        Run(new Destination { Wait = _ => Timeout.InfiniteTimeSpan }, sink, registered: false, TimeSpan.FromMilliseconds(1500));
        Assert.InRange(clock.ElapsedMilliseconds, 1400, 2900);
        Assert.NotNull(sink.Summary);
    }

    // One destination is slow at first, and the other one takes everything except the last event. The setting is one
    // limit for both.
    [Fact]
    public void TwoDestinationsShareOneDrainTimeout()
    {
        using var sink = new Records();
        int slow = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Run([new Destination { Wait = _ => ++slow == 1 ? TimeSpan.FromMilliseconds(1800) : TimeSpan.Zero },
            new Destination { Wait = name => name == "run.completed" ? Timeout.InfiniteTimeSpan : TimeSpan.Zero }], sink, registered: false, TimeSpan.FromSeconds(4));
        Assert.InRange(clock.ElapsedMilliseconds, 3900, 5500);
        Assert.NotNull(sink.Summary);
    }

    // However many destinations are stuck, half of the time stays for the last event.
    [Fact]
    public void StuckDestinationsLeaveAHealthyOneTimeForTheLastEvent()
    {
        using var sink = new Records();
        var healthy = new Destination { Wait = name => TimeSpan.FromMilliseconds(name == "run.completed" ? 800 : 0) };
        Run([.. Enumerable.Range(0, 4).Select(_ => new Destination { Wait = _ => Timeout.InfiniteTimeSpan }), healthy],
            sink, registered: false, TimeSpan.FromSeconds(4));
        Assert.Contains("run.completed", healthy.Done);
    }

    // A destination can take the events of the activities and confirm them late. The last events of the run must not wait for that.
    [Fact]
    public void TheLastEventsLeaveAlthoughNothingIsConfirmed()
    {
        var target = new Unconfirmed();
        using var sink = new Records();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Run(target, sink, registered: false, TimeSpan.FromMilliseconds(1500));
        Assert.InRange(clock.ElapsedMilliseconds, 1400, 5000);
        Assert.Equal(["run.started", "process.start", "run.completed"], target.Names);
        using var json = JsonDocument.Parse(sink.Summary!);
        var counters = json.RootElement.GetProperty("health"u8).GetProperty("sinks"u8).EnumerateArray().Single(item => item.GetProperty("name"u8).GetString() == "Target");
        Assert.Equal((3, 0), (counters.GetProperty("accepted"u8).GetInt64(), counters.GetProperty("exported"u8).GetInt64()));
    }

    private static void Run(ISink target, Records sink, bool registered, TimeSpan drain) => Run([target], sink, registered, drain);

    private static void Run(ISink[] targets, Records sink, bool registered, TimeSpan drain)
    {
        using var job = new RobotJob();
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, RegisteredSinks = registered,
            Destinations = [.. targets.Select(target => new SecurityDestination(() =>
                new(target, new() { DiagnosticName = "Target", MaxRetries = 0, BatchDelay = TimeSpan.Zero, DrainTimeout = drain })))]
        });
        Assert.Null(job.Run(new StartProcess(), new RunSummaryExtension(), forwarder, sink));
    }

    private sealed class Destination : ISink
    {
        internal Exception? Error { get; init; }
        /// <summary>How long a batch takes, from the name of its last record.</summary>
        internal Func<string, TimeSpan> Wait { get; init; } = _ => TimeSpan.Zero;
        internal List<string> Done { get; } = [];

        public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            await Task.Delay(Wait(NameOf(batch[^1])), cancellationToken);
            if (Error != null) throw Error;
            Done.AddRange(batch.Select(NameOf));
        }
    }

    private static string NameOf(SinkEvent item)
    {
        using var record = JsonDocument.Parse(item.Properties["Record"]);
        return record.RootElement.GetProperty(SecurityRecord.Name).GetString()!;
    }

    private sealed class Unconfirmed : IConfirmingSink
    {
        public void Hurry(long until) { }

        internal List<string> Names { get; } = [];
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            // A request takes a moment and ends with the time for the last events.
            await Task.Delay(100, cancellationToken);
            Names.AddRange(batch.Select(NameOf));
            var result = new TaskCompletionSource<IReadOnlySet<int>>();
            cancellationToken.Register(() => result.TrySetCanceled());
            return result.Task;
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
