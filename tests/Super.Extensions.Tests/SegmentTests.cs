using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

/// <summary>A workflow that is saved and loaded again: its trace, its saved state and the delivery before each save.</summary>
public sealed class SegmentTests : IDisposable
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory();
    private readonly MemoryInstanceStore _store = new();

    public SegmentTests() => File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
        """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");

    public void Dispose() => _project.Delete(recursive: true);

    [Fact]
    public void TheIdOfASegmentFollowsTheDocumentedFormula()
    {
        var job = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        var workflow = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
        RunTrace Segment(Guid? key, SavedSegment? saved = null)
        {
            var trace = new RunTrace();
            if (saved != null) trace.Resume(saved);
            trace.Bind(null, key);
            trace.Identify(key, workflow);
            return trace;
        }

        // First 16 digits of SHA-256 over "job/workflow/ordinal". Computed outside .NET.
        var first = Segment(job);
        Assert.Equal((1, "23498fc5d9061f30"), (first.Segment, first.SpanId));
        var second = Segment(job, first.Save());
        Assert.Equal((2, "8c5df29954748464", "23498fc5d9061f30"), (second.Segment, second.SpanId, second.Previous?.SpanId));
        Assert.Equal((job.ToString("N"), first.TraceId), (first.TraceId, second.TraceId));
        Assert.Equal("24bd9550cc82ce75", Segment(null).SpanId);

        // An earlier version saved no trace. The ordinal still tells that this is not the first part.
        var old = Segment(job, new(1, null, null));
        Assert.Equal((2, job.ToString("N"), (TraceContext?)null), (old.Segment, old.TraceId, old.Previous));

        // An ID that another system has seen stays.
        var used = new RunTrace();
        var sent = used.Current(recorded: true).SpanId;
        used.Identify(job, workflow);
        Assert.Equal(sent, used.SpanId);
    }

    [Fact]
    public void CodedRunsOfOneInstanceDoNotShareASegmentId()
    {
        var id = Guid.NewGuid();
        var seen = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            using var run = SuperCode.Begin("Code", workflowInstanceId: id);
            seen.Add(run.TraceParent!);
        }
        Assert.Equal(2, seen.Select(static text => text[36..52]).Distinct().Count());
    }

    [Fact]
    public async Task TheSavedStateHoldsOnlyPlainValuesOfSuper()
    {
        const string secret = "synthetic-credential-value";
        var pipeline = new SinkPipeline(new Sink());
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { TraceParent = $"00-{Trace}-b7ad6b7169203331-01", TraceState = "vendor=opaque" },
                new Use(context => pipeline.TryEnqueueExplicit(new("Order", new Dictionary<string, string> { ["Id"] = "7" }), context)),
                new WaitForSignal(),
            }
        };
        var app = Create(root, new() { ["Super.AppInsights.InstrumentationKey"] = secret });
        var id = app.Id;
        await RunToBookmark(app);
        await Unload(app);

        var saved = XmlConvert.DecodeName(_store.Export(id))!;
        // The store writes the type of every object, so this finds one at any depth.
        Assert.Contains("System.Activities.Runtime.ActivityExecutor", saved);
        Assert.DoesNotMatch(new Regex(@"(Super\.(Extensions|AppInsights|OpenTelemetry)[\w.]*|UiPath\.\w*\.?Activities\.Api[\w.]*|System\.Diagnostics\.\w+), "), 
            saved.Replace("Super.Extensions.Tests, ", ""));
        Assert.DoesNotContain(secret, saved);
        Assert.DoesNotContain("vendor=opaque", saved);
        Assert.Equal(["CallerTraceParent", "Initialized", "Segment", "TraceParent"], SavedNames(_store.Export(id)));
    }

    // Such a host tracks a workflow without Super Initialize. One that runs later finds the trace as well.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHostWithItsOwnExtensionsContinuesTheTrace(bool initialize)
    {
        var parts = new List<RunContext>();
        Use See() => new(context => parts.Add(SuperExtensions.ContextForRun(context)!));
        var root = new Sequence
        {
            Activities =
            {
                See(), new WaitForSignal(), See(), new WaitForSignal(), initialize ? new SuperInitialize() : new Sequence(), See(),
            }
        };
        Guid? id = null;
        for (int part = 0; part < 3; part++)
        {
            id = await RunPart(Create(root).UseSuperExtensions(root, [new RecordingExtension()]), id);
            if (part == 0) Assert.Equal(["Segment", "TraceParent"], SavedNames(_store.Export(id.Value)));
        }
        Assert.Equal([1, 2, 3], parts.Select(static run => run.Segment));
        Assert.Single(parts.Select(static run => run.TraceId).Distinct());
        Assert.Equal([null, parts[0].SegmentId, parts[1].SegmentId], parts.Select(static run => run.PreviousSegmentId));
        Assert.Equal(3, parts.Select(static run => run.SegmentId).Distinct().Count());
        Assert.Equal(initialize ? SuperAttachState.Attached : null, SuperExtensions.GetAttachStatus(id!.Value)?.State);
    }

    [Fact]
    public async Task APartThatNobodyTracksKeepsTheTraceForTheNextOne()
    {
        var parts = new List<RunContext?>();
        Use See() => new(context => parts.Add(SuperExtensions.ContextForRun(context)));
        var root = new Sequence
        {
            Activities = { See(), new WaitForSignal(), See(), new WaitForSignal(), new SuperInitialize(), See() }
        };
        var id = await RunPart(Create(root).UseSuperExtensions(root, [new RecordingExtension()]), null);
        // A Robot has no extensions before Super Initialize runs.
        id = await RunPart(Create(root), id);
        await RunPart(Create(root), id);
        Assert.Equal([1, null, 2], parts.Select(static run => run?.Segment));
        Assert.Equal((parts[0]!.TraceId, parts[0]!.SegmentId), (parts[2]!.TraceId, parts[2]!.PreviousSegmentId));
    }

    [Fact]
    public async Task ATurnedOffHostSavesNothing()
    {
        var root = new Sequence { Activities = { new WriteMessage(), new WaitForSignal() } };
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
            var id = await RunPart(Create(root).UseSuperExtensions(root, [new RecordingExtension()]), null);
            Assert.Empty(SavedNames(_store.Export(id)));
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
    }

    private static IEnumerable<string> SavedNames(string saved) =>
        Regex.Matches(XmlConvert.DecodeName(saved)!, @"\{urn:super:extensions:v1\}(\w+)").Select(match => match.Groups[1].Value).Order();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASaveSendsWhatIsQueuedFirst(bool unload)
    {
        // Without a flush the batch would wait for half a minute. The process can end after an unload, so both wait for the sink.
        var sink = new Sink { Delay = TimeSpan.FromMilliseconds(300) };
        var pipeline = new SinkPipeline(sink, new() { BatchDelay = TimeSpan.FromSeconds(30) });
        var app = Create(Queueing(pipeline));
        await RunToBookmark(app);
        Assert.Empty(sink.Names);
        if (unload) await Unload(app);
        else app.Persist(Timeout);
        Assert.Equal(["Order"], sink.Names);
        Assert.False(pipeline.IsClosing);
        if (!unload) await Unload(app);
        pipeline.Dispose();
    }

    [Fact]
    public async Task AStuckSinkDelaysOneSaveForABoundedTimeAndFailsNone()
    {
        using var sink = new Sink { Block = true };
        var pipeline = new SinkPipeline(sink, new() { DrainTimeout = TimeSpan.FromMilliseconds(300) });
        var healthy = new Sink();
        using var other = new SinkPipeline(healthy, new() { BatchDelay = TimeSpan.FromSeconds(30) });
        var app = Create(Queueing(pipeline, other));
        await RunToBookmark(app);

        var clock = Stopwatch.StartNew();
        app.Persist(Timeout);
        Assert.InRange(clock.ElapsedMilliseconds, 1900, 4000);
        // One wait for all of them. The stuck one does not hold back the others.
        Assert.Equal(["Order"], healthy.Names);

        // The sink has not answered in the meantime, so the next save does not wait again.
        clock.Restart();
        for (int i = 0; i < 5; i++) app.Persist(Timeout);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 1500);

        await Unload(app);
        Assert.Equal((1, 0), (pipeline.AcceptedCount, pipeline.DroppedCount));
        sink.Release();
        Assert.True(pipeline.Flush());
        pipeline.Dispose();
    }

    [Fact]
    public async Task ASaveWithAShortTimeoutStillReachesTheStore()
    {
        using var sink = new Sink { Block = true };
        var pipeline = new SinkPipeline(sink, new() { DrainTimeout = TimeSpan.FromSeconds(30) });
        var app = Create(Queueing(pipeline));
        var id = app.Id;
        await RunToBookmark(app);
        var clock = Stopwatch.StartNew();
        app.Persist(TimeSpan.FromSeconds(1));
        Assert.InRange(clock.ElapsedMilliseconds, 400, 950);
        Assert.NotEmpty(_store.Export(id));
        await Unload(app);
        sink.Release();
    }

    [Fact]
    public void AnUnloadSharesOneLimitAmongItsSinks()
    {
        var sinks = Enumerable.Range(0, 3).Select(_ => new Sink { Block = true }).ToArray();
        var pipelines = sinks.Select(sink => new SinkPipeline(sink, new() { DrainTimeout = TimeSpan.FromSeconds(10) })).ToArray();
        foreach (var pipeline in pipelines) Assert.True(pipeline.TryEnqueue(new("Order")));
        var clock = Stopwatch.StartNew();
        SinkPipeline.RunWithin(TimeSpan.FromMilliseconds(400), () =>
        {
            foreach (var pipeline in pipelines) Assert.False(pipeline.Flush());
        });
        Assert.InRange(clock.ElapsedMilliseconds, 350, 3000);
        foreach (var sink in sinks) sink.Release();
        // The limit ends with the action.
        Assert.All(pipelines, pipeline => Assert.True(pipeline.Flush()));
        foreach (var pipeline in pipelines) pipeline.Dispose();
    }

    // The limit of the host can be much longer than the timeouts of the sinks.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheTimeoutsOfStuckSinksDoNotAddUp(bool close)
    {
        var sinks = Enumerable.Range(0, 4).Select(_ => new Sink { Block = true }).ToArray();
        var pipelines = sinks.Select(sink => new SinkPipeline(sink, new() { DrainTimeout = TimeSpan.FromSeconds(1) })).ToArray();
        foreach (var pipeline in pipelines) Assert.True(pipeline.TryEnqueue(new("Order")));
        var clock = Stopwatch.StartNew();
        SinkPipeline.RunWithin(Timeout, () =>
        {
            foreach (var pipeline in pipelines) pipeline.BeginFlush(Environment.TickCount64);
            foreach (var pipeline in pipelines)
                if (close) pipeline.Dispose();
                else Assert.False(pipeline.Flush());
        });
        Assert.InRange(clock.ElapsedMilliseconds, 900, 2900);
        foreach (var sink in sinks) sink.Release();
        // Later flushes have their own time again.
        if (!close) Assert.All(pipelines, pipeline => Assert.True(pipeline.Flush()));
        foreach (var pipeline in pipelines) pipeline.Dispose();
    }

    // An unload asks all queues of the run at its start, after the last spans and once more at its end.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALaterRequestGivesAStuckSinkNoNewTime(bool close)
    {
        Sink[] sinks = [new() { Block = true }, new() { Block = true }, new() { Delay = TimeSpan.FromMilliseconds(100) }];
        var options = new SinkOptions { DrainTimeout = TimeSpan.FromSeconds(1), BatchDelay = TimeSpan.FromSeconds(30) };
        SinkPipeline[] pipelines = [.. sinks.Select(sink => new SinkPipeline(sink, options))];
        var run = new SinkDiagnostics();
        void Send(string name)
        {
            foreach (var pipeline in pipelines) Assert.Equal(!pipeline.IsClosing, pipeline.TryEnqueue(new(name)));
        }
        for (int i = 0; i < pipelines.Length; i++) run.Register($"Sink {i}", pipelines[i]);
        Send("First");
        var clock = Stopwatch.StartNew();
        SinkPipeline.RunWithin(Timeout, () =>
        {
            run.BeginFlush();
            Send("Span");
            run.BeginFlush();
            pipelines[0].Dispose();
            Assert.InRange(clock.ElapsedMilliseconds, 900, 1900);
            // The working queue keeps its own time for what comes after the others have used theirs up.
            Send("Late");
            if (close) SinkShutdown.Drain(pipelines[1..]);
            else run.Flush();
        });
        Assert.InRange(clock.ElapsedMilliseconds, 1000, 1950);
        Assert.Equal(["First", "Span", "Late"], sinks[2].Names);
        foreach (var sink in sinks) sink.Release();
        foreach (var pipeline in pipelines) pipeline.Dispose();
    }

    // A sink without events can still hang while it closes its connection.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TheCleanupOfAllSinksSharesOneTimeout(int events)
    {
        var sinks = Enumerable.Range(0, 4).Select(_ => new Sink { BlockCleanup = true }).ToArray();
        var options = new SinkOptions { DrainTimeout = TimeSpan.FromSeconds(1), BatchDelay = TimeSpan.Zero };
        SinkPipeline[] pipelines = [.. sinks.Select(sink => new SinkPipeline(sink, options))];
        foreach (var pipeline in pipelines)
        {
            for (int i = 0; i < events; i++) Assert.True(pipeline.TryEnqueue(new("Order")));
            Assert.True(SpinWait.SpinUntil(() => pipeline.ExportedCount == events, Timeout));
        }
        var clock = Stopwatch.StartNew();
        SinkPipeline.RunWithin(Timeout, () => { foreach (var pipeline in pipelines) pipeline.Dispose(); });
        Assert.InRange(clock.ElapsedMilliseconds, 900, 1900);
        foreach (var sink in sinks) sink.Release();
        Assert.All(pipelines, pipeline => Assert.True(pipeline.Completion.Wait(Timeout)));
    }

    [Fact]
    public void ACheckpointDoesNotWaitForEventsOfAnotherRun()
    {
        var sink = new Sink { Delay = TimeSpan.FromMilliseconds(200) };
        var pipeline = new SinkPipeline(sink, new() { BatchDelay = TimeSpan.FromSeconds(30) });
        for (int save = 1; save <= 2; save++)
        {
            Assert.True(pipeline.TryEnqueue(new("Mine")));
            long mine = pipeline.BeginFlush(Environment.TickCount64);
            Assert.True(SpinWait.SpinUntil(() => sink.Exporting, Timeout));
            Assert.True(pipeline.TryEnqueue(new("Other")));
            var clock = Stopwatch.StartNew();
            pipeline.AwaitCheckpoint(mine, Environment.TickCount64 + 10_000);
            Assert.InRange(clock.ElapsedMilliseconds, 0, 5_000);
            // The second save sends the other event of the first one too. No wait was skipped.
            Assert.Equal(save, sink.Names.Count(name => name == "Mine"));
        }
        pipeline.Dispose();
    }

    // Between the request and the wait of one run, another run can save as well.
    [Fact]
    public void ACheckpointKeepsItsTargetWhenAnotherRunAsksForMore()
    {
        using var sink = new Sink { Blocked = "Other" };
        var pipeline = new SinkPipeline(sink, new() { BatchDelay = TimeSpan.FromSeconds(30) });
        Assert.True(pipeline.TryEnqueue(new("Mine")));
        long mine = pipeline.BeginFlush(Environment.TickCount64);
        Assert.True(SpinWait.SpinUntil(() => sink.Names.Length == 1, Timeout));
        Assert.True(pipeline.TryEnqueue(new("Other")));
        long both = pipeline.BeginFlush(Environment.TickCount64);
        Assert.Equal((1, 2), (mine, both));

        var clock = Stopwatch.StartNew();
        pipeline.AwaitCheckpoint(mine, Environment.TickCount64 + 10_000);
        // The queue does not count as stalled either, so the other run waits for its own event.
        pipeline.AwaitCheckpoint(both, Environment.TickCount64 + 500);
        Assert.InRange(clock.ElapsedMilliseconds, 450, 5_000);
        Assert.Equal(["Mine"], sink.Names);
        sink.Release();
        pipeline.Dispose();
        Assert.Equal(["Mine", "Other"], sink.Names);
    }

    [Fact]
    public void AStuckSinkLeavesAnUnloadTimeForTheLastEventsOfTheOthers()
    {
        var stuck = new Sink { Block = true };
        var healthy = new Sink();
        var options = new SinkOptions { BatchDelay = TimeSpan.FromSeconds(30), DrainTimeout = TimeSpan.FromSeconds(30) };
        SinkPipeline[] pipelines = [new(stuck, options), new(healthy, options)];
        var run = new SinkDiagnostics();
        foreach (var pipeline in pipelines)
        {
            run.Register("Sink", pipeline);
            Assert.True(pipeline.TryEnqueue(new("Step")));
        }
        var clock = Stopwatch.StartNew();
        SinkPipeline.RunWithin(TimeSpan.FromSeconds(3), () =>
        {
            // The run summary needs final counters and follows this wait.
            run.Settle();
            Assert.InRange(clock.ElapsedMilliseconds, 1400, 2500);
            Assert.Equal(["Step"], healthy.Names);
            foreach (var pipeline in pipelines) Assert.True(pipeline.TryEnqueue(new("Summary")));
            run.BeginFlush();
            foreach (var pipeline in pipelines) pipeline.Flush();
        });
        Assert.InRange(clock.ElapsedMilliseconds, 2900, 6000);
        Assert.Equal(["Step", "Summary"], healthy.Names);
        stuck.Release();
        foreach (var pipeline in pipelines) pipeline.Dispose();
    }

    [Theory]
    // It neither waits for that event nor loses the time for its own last one.
    [InlineData(30)]
    [InlineData(2)]
    public async Task TheEndOfARunIgnoresLaterEventsOfAnotherRun(int seconds)
    {
        var stuck = new Sink { Block = true };
        var shared = new Sink();
        var pipeline = new SinkPipeline(shared, new() { BatchDelay = TimeSpan.FromSeconds(30), DrainTimeout = TimeSpan.FromSeconds(seconds) });
        SinkPipeline[] pipelines = [new(stuck, new() { DrainTimeout = TimeSpan.FromSeconds(2) }), pipeline];
        var run = new SinkDiagnostics();
        foreach (var item in pipelines)
        {
            run.Register("Sink", item);
            Assert.True(item.TryEnqueue(new("Step")));
        }
        // The first event leaves when this run ends. The wait for the stuck sink follows.
        var other = Task.Run(() => SpinWait.SpinUntil(() => shared.Names.Length == 1, Timeout) && pipeline.TryEnqueue(new("Other")));
        var clock = Stopwatch.StartNew();
        SinkPipeline.ShareTimeouts(() =>
        {
            run.Settle();
            Assert.InRange(clock.ElapsedMilliseconds, 1900, 15_000);
            Assert.Equal(["Step"], shared.Names);
            Assert.True(pipeline.TryEnqueue(new("Summary")));
            Assert.True(pipeline.Flush());
        });
        Assert.True(await other);
        Assert.Contains("Summary", shared.Names);
        stuck.Release();
        foreach (var item in pipelines) item.Dispose();
    }

    private static Sequence Queueing(params SinkPipeline[] pipelines) => new()
    {
        Activities =
        {
            new SuperInitialize(),
            new Use(context => { foreach (var item in pipelines) Assert.True(item.TryEnqueueExplicit(new("Order"), context)); }),
            new WaitForSignal(),
        }
    };

    private WorkflowApplication Create(Activity root, Dictionary<string, object>? settings = null)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        robot.JobInformation = FakeJobInformation.Create(_project.FullName);
        settings ??= [];
        settings[SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(RecordingExtension).FullName!;
        robot.Settings = new DictionarySettingsReader(settings);
        var app = new WorkflowApplication(root) { InstanceStore = _store };
        app.Extensions.Add(runtime);
        return app;
    }

    // Runs until the workflow waits or ends. Each part has its own application, as on another Robot.
    private static async Task<Guid> RunPart(WorkflowApplication app, Guid? saved)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.PersistableIdle = _ => PersistableIdleAction.Unload;
        app.Completed = e => { if (e.TerminationException is { } error) ended.TrySetException(error); };
        app.Unloaded = _ => ended.TrySetResult();
        app.Aborted = e => ended.TrySetException(e.Reason);
        if (saved is { } id)
        {
            app.Load(id, Timeout);
            Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        }
        else app.Run(Timeout);
        await ended.Task.WaitAsync(Timeout);
        return app.Id;
    }

    private static async Task RunToBookmark(WorkflowApplication app)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Aborted = e => idle.TrySetException(e.Reason);
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
    }

    private static async Task Unload(WorkflowApplication app)
    {
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Unloaded = _ => unloaded.TrySetResult();
        app.Aborted = e => unloaded.TrySetException(e.Reason);
        app.Unload(Timeout);
        await unloaded.Task.WaitAsync(Timeout);
    }

    private sealed class Use(Action<ActivityContext> action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action(context);
    }

    private sealed class Sink : ISink, IDisposable
    {
        private readonly ManualResetEventSlim _answer = new();
        private readonly List<string> _names = [];
        internal bool Block { get; init; }
        internal string? Blocked { get; init; }
        internal bool BlockCleanup { get; init; }
        internal TimeSpan Delay { get; init; }
        internal bool Exporting { get; private set; }
        internal string[] Names { get { lock (_names) return [.. _names]; } }
        internal void Release() => _answer.Set();

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Exporting = true;
            if (Block || batch.Any(item => item.Name == Blocked)) _answer.Wait(Timeout, CancellationToken.None);
            if (Delay > TimeSpan.Zero) Thread.Sleep(Delay);
            lock (_names) _names.AddRange(batch.Select(static item => item.Name));
            Exporting = false;
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            if (BlockCleanup) _answer.Wait(Timeout);
            else _answer.Set();
        }
    }
}
