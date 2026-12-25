using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using ActivityContext = System.Diagnostics.ActivityContext;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Coordination.Activities.Tests;

// Listeners subscribe for the whole process.
[CollectionDefinition("Coordination diagnostics", DisableParallelization = true)]
public sealed class DiagnosticsCollection;

[Collection("Coordination diagnostics")]
public sealed class DiagnosticsTests
{
    private const string Source = "Super.Coordination.Activities";
    private readonly TestServer _server = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly Robot _robot = Robot.Create();
    private readonly List<TraceActivity> _spans = [];
    private readonly List<(string Name, string? Unit, double Value, Dictionary<string, object?> Tags)> _measurements = [];

    private async Task<WorkflowApplicationCompletedEventArgs> Run(System.Activities.Activity workflow) =>
        await new Job(workflow, _server, _robot.Runtime).Start().Completed;

    private ActivityListener Trace()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = _spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private MeterListener Measure()
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, subscriber) =>
            {
                if (instrument.Meter.Name == Source) subscriber.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
        listener.Start();
        return listener;

        void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            _measurements.Add((instrument.Name, instrument.Unit, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
    }

    private static Dictionary<string, object?> Tags(string outcome, bool contended, string primitive = "lock") => new()
    {
        ["coordination.primitive"] = primitive,
        ["coordination.provider"] = "sql_server",
        ["coordination.outcome"] = outcome,
        ["coordination.contended"] = contended
    };

    [Fact]
    public async Task ReportsAnImmediateEntry()
    {
        using var trace = Trace();
        using var measure = Measure();
        await Run(Lock(Step(() => { })));
        var (name, unit, value, tags) = Assert.Single(_measurements);
        Assert.Equal(("super.coordination.wait.duration", "s"), (name, unit));
        Assert.InRange(value, 0, 20);
        Assert.Equal(Tags("acquired", contended: false), tags);
        var span = Assert.Single(_spans);
        Assert.Equal("AcquireLease", span.OperationName);
        Assert.Equal(ResourceKey.Short(ResourceKey.Create("lock", "ledger")), span.GetTagItem("coordination.resource"));
        Assert.Equal(1, span.GetTagItem("coordination.attempts"));
        Assert.Equal(6, span.TagObjects.Count());
        Assert.Empty(_robot.Lines);
    }

    [Fact]
    public async Task ReportsWaitTimeAndContention()
    {
        using var trace = Trace();
        using var measure = Measure();
        var holder = await _server.Hold("lock", "ledger");
        var job = Run(Lock(Step(() => { }), wait: 25));
        await Task.Delay(300);
        await holder.CloseAsync();
        await job;
        var (_, _, value, tags) = Assert.Single(_measurements);
        Assert.InRange(value, 0.29, 25);
        Assert.Equal(Tags("acquired", contended: true), tags);
        var span = Assert.Single(_spans);
        // The span covers the wait although it is created at its end.
        Assert.InRange(span.Duration.TotalSeconds, value - 0.1, value + 1);
        Assert.True((int)span.GetTagItem("coordination.attempts")! > 1);

        var key = ResourceKey.Short(ResourceKey.Create("lock", "ledger"));
        Assert.All(_robot.Lines, line => Assert.Equal(TraceEventType.Information, line.EventType));
        Assert.Collection(_robot.Lines.Select(line => line.Message),
            line => Assert.Equal($"[Super.Coordination.Activities] Lock Scope waits up to 25 s for lock {key}.", line),
            line => Assert.Matches($@"^\[Super\.Coordination\.Activities\] Lock Scope got lock {key} after \d+(\.\d)? s\.$", line));
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("failed")]
    [InlineData("canceled")]
    public async Task ReportsEveryOutcomeOnce(string outcome)
    {
        using var measure = Measure();
        if (outcome == "failed") _server.Connecting = _ => throw new CoordinationStoreException("No answer.");
        else await _server.Hold("lock", "ledger");
        var job = new Job(Lock(Step(() => { }), wait: outcome == "canceled" ? 25 : 0), _server, _robot.Runtime).Start();
        if (outcome == "canceled")
        {
            await ManualClock.Eventually(() => _server.Attempts > 2);
            job.App.Cancel(Job.Limit);
        }
        await job.Completed;
        // The busy activity made a single attempt. Another job refused it all the same.
        Assert.Equal(Tags(outcome, contended: outcome != "failed"), Assert.Single(_measurements).Tags);
    }

    [Fact]
    public async Task ReportsASkippedStepAsDone()
    {
        using var measure = Measure();
        RunOnce Once() => Ready(new RunOnce { Key = "INV-1/post", Body = Body() });
        await Run(Once());
        await Run(Once());
        Assert.Equal([Tags("acquired", contended: false, "step"), Tags("done", contended: false, "step")], _measurements.Select(one => one.Tags));
    }

    [Fact]
    public async Task CountsLostLeases()
    {
        using var measure = Measure();
        await Run(Ready(new SemaphoreScope { Resource = "ledger", Body = Body(Forever(_server.Restart)) }));
        var (_, unit, value, tags) = Assert.Single(_measurements, one => one.Name == "super.coordination.leases.lost");
        Assert.Equal(("{lease}", 1), (unit, value));
        Assert.Equal(new() { ["coordination.primitive"] = "semaphore", ["coordination.provider"] = "sql_server" }, tags);
        Assert.Equal(2, _measurements.Count);
    }

    [Fact]
    public async Task ReportsEveryChangeOfACircuitOnce()
    {
        using var trace = Trace();
        using var measure = Measure();
        const string resource = "customer 4711 of Example Bank";
        var clock = new ManualClock();
        var server = new TestServer(clock);
        async Task<string> Call(System.Activities.Activity body) =>
            (await new Job(Circuit(body, threshold: 2, resource), server, _robot.Runtime).Start().Completed).TerminationException?.ToString() ?? "";
        var text = "";
        for (var failure = 0; failure < 2; failure++) await Call(Step(() => throw new TimeoutException()));
        text += await Call(Step(() => { }));
        clock.Sleep(60);
        await Call(Step(() => throw new TimeoutException()));
        clock.Sleep(60);
        await Call(Step(() => { }));
        await Call(Step(() => { }));

        var name = "circuit " + ResourceKey.Short(ResourceKey.Create("circuit", resource));
        string[] lines =
        [
            $"opened {name} for 60 s, because 2 bodies failed within 60 s.", $"tests {name} after its break.",
            $"opened {name} for 60 s, because the test failed.", $"tests {name} after its break.", $"closed {name}, because the test succeeded."
        ];
        Assert.Equal(lines.Select(line => $"[{Source}] Circuit Breaker Scope {line}"), _robot.Lines.Select(line => line.Message));
        Assert.Equal([TraceEventType.Warning, TraceEventType.Information, TraceEventType.Warning, TraceEventType.Information, TraceEventType.Information],
            _robot.Lines.Select(line => line.EventType));

        string[] states = ["open", "half_open", "open", "half_open", "closed"];
        var changes = _measurements.Where(one => one.Name == "super.coordination.circuit.transitions").ToList();
        Assert.Equal(states.Select(state => new Dictionary<string, object?> { ["coordination.provider"] = "sql_server", ["coordination.circuit.state"] = state }),
            changes.Select(one => one.Tags));
        Assert.All(changes, one => Assert.Equal(("{transition}", 1), (one.Unit, one.Value)));
        var spans = _spans.Where(span => span.OperationName == "ChangeCircuit").ToList();
        Assert.Equal(states, spans.Select(span => span.GetTagItem("coordination.circuit.state")));
        Assert.All(spans, span => Assert.Equal(name[8..], span.GetTagItem("coordination.resource")));
        Assert.Contains(_measurements, one => Tags("busy", contended: true, "circuit").SequenceEqual(one.Tags));

        text += string.Join('\n', _robot.Lines.Select(line => line.Message).Concat(_spans.SelectMany(span => span.TagObjects).Select(tag => $"{tag.Value}")));
        Assert.DoesNotContain(resource, text);
        Assert.DoesNotContain("password", text);
        Assert.Contains("CircuitOpenException", text);
    }

    [Fact]
    public async Task ReportsStateOfOneJobWithoutAServer()
    {
        using var measure = Measure();
        var scope = Limit(Step(() => { }));
        (scope.SharedBy, scope.ConnectionString) = (StateSharing.ThisJob, new());
        Assert.Null((await Run(scope)).TerminationException);
        var tags = Assert.Single(_measurements).Tags;
        Assert.Equal(("limit", "in_memory", "acquired"), (tags["coordination.primitive"], tags["coordination.provider"], tags["coordination.outcome"]));
    }

    [Fact]
    public async Task NeverShowsTheResourceOrTheConnection()
    {
        using var trace = Trace();
        using var measure = Measure();
        const string resource = "customer 4711 of Example Bank";
        var holder = await _server.Hold("lock", resource);
        var busy = await Run(Lock(Step(() => { }), wait: 0.2, resource));
        await holder.CloseAsync();
        var lost = await Run(Lock(Forever(_server.Restart), resource: resource));
        var text = string.Join('\n', _robot.Lines.Select(line => line.Message)
            .Concat(_spans.SelectMany(span => span.TagObjects).Concat(_measurements.SelectMany(one => one.Tags)).Select(tag => $"{tag.Value}"))
            .Append(busy.TerminationException.ToString()).Append(lost.TerminationException.ToString()));
        Assert.DoesNotContain(resource, text);
        Assert.DoesNotContain("synthetic", text);
        Assert.DoesNotContain("password", text);
        Assert.Contains(ResourceKey.Short(ResourceKey.Create("lock", resource)), text);
    }

    [Fact]
    public async Task FailingListenersAndLoggerDoNotAffectTheWorkflow()
    {
        using var trace = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = _ => throw new InvalidOperationException("Trace unavailable."),
            ActivityStopped = _ => throw new InvalidOperationException("Trace unavailable.")
        };
        ActivitySource.AddActivityListener(trace);
        using var measure = new MeterListener { InstrumentPublished = (instrument, subscriber) => subscriber.EnableMeasurementEvents(instrument) };
        var fails = true;
        measure.SetMeasurementEventCallback<double>((_, _, _, _) =>
        {
            if (fails) throw new InvalidOperationException("Metric unavailable.");
        });
        measure.Start();
        _robot.Broken = true;
        var ran = false;
        var before = TraceActivity.Current;
        var end = await Run(Lock(Step(() => ran = true)));
        // .NET 8 still calls a listener after its end. It would hide the values from the listeners of other tests.
        fails = false;
        Assert.True(ran);
        Assert.Null(end.TerminationException);
        Assert.Same(before, TraceActivity.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListenerThatOutlastsTheLeaseLetsNoStepRun(bool scope)
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        using var measure = new MeterListener
        {
            InstrumentPublished = (instrument, subscriber) =>
            {
                if (instrument.Meter.Name == Source) subscriber.EnableMeasurementEvents(instrument);
            }
        };
        measure.SetMeasurementEventCallback<double>((_, _, _, _) => clock.Sleep(server.Validity.TotalSeconds));
        measure.Start();
        var ran = false;
        var step = Step(() => ran = true);
        var handle = new Variable<LockHandle?>();
        var acquire = Ready(new AcquireLock { Resource = "ledger", Handle = new OutArgument<LockHandle?>(handle) });
        var error = await new Job(scope ? Lock(step) : new Sequence { Variables = { handle }, Activities = { acquire, step } },
            server, _robot.Runtime).Start().Fails<LeaseLostException>();
        Assert.False(ran);
        Assert.EndsWith("before the next step could start. No step ran without protection.", error.Message);
        Assert.Contains(" lost lock ", Assert.Single(_robot.Texts(TraceEventType.Warning)));
        Assert.True(server.AllClosed);
    }

    [Fact]
    public async Task AbortBeforeTheClosingStepStartsStillEndsTheTestOfACircuit()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        await new Job(Circuit(Step(() => throw new HttpRequestException("503")), threshold: 1), server).Start().Fails<HttpRequestException>();
        clock.Sleep(60);
        // The server starts the test, but its slow answer keeps the body from running.
        server.Asking = request =>
        {
            if (request.Operation == RecordOperation.Swap)
            {
                server.Asking = _ => Task.CompletedTask;
                clock.Sleep(3);
            }
            return Task.CompletedTask;
        };
        string Probe() => Activities.Circuit.Read(server.Records.Ask(new(RecordOperation.Read, ResourceKey.Create("circuit", "invoices/api"))).Outputs).Circuit.Probe;
        var ran = false;
        var scope = Circuit(Step(() => ran = true));
        scope.LeaseDuration = TimeSpan.FromSeconds(5);
        var job = new Job(scope, server);
        var test = "";
        using var measure = new MeterListener
        {
            InstrumentPublished = (instrument, subscriber) =>
            {
                if (instrument.Meter.Name == Source) subscriber.EnableMeasurementEvents(instrument);
            }
        };
        // The scope schedules its closing step right after this callback, and the workflow stops before that step.
        measure.SetMeasurementEventCallback<double>((_, _, _, _) =>
        {
            test = Probe();
            job.App.Abort();
        });
        measure.Start();
        await Assert.ThrowsAsync<WorkflowApplicationAbortedException>(() => job.Start().Completed);
        await ManualClock.Eventually(() => Probe().Length == 0 && server.AllClosed);
        Assert.NotEmpty(test);
        Assert.False(ran);
    }

    [Fact]
    public void RecoversWhenAListenerFailsDuringTheFirstPublication()
    {
        const string name = "Super.Coordination.Activities.Tests.Publication";
        var diagnostics = new CoordinationDiagnostics(name);
        var target = new LeaseTarget(CoordinationProvider.Redis, "lock", ResourceKey.Create("lock", "ledger"));
        void Report() => WorkflowInvoker.Invoke(new Probe(() => diagnostics.Waited(target, "acquired", false, 1, TimeSpan.Zero)));
        using (var trace = new ActivityListener { ShouldListenTo = source => source.Name == name ? throw new InvalidOperationException() : false })
        using (var measure = new MeterListener { InstrumentPublished = (instrument, _) => { if (instrument.Meter.Name == name) throw new InvalidOperationException(); } })
        {
            ActivitySource.AddActivityListener(trace);
            measure.Start();
            Report();
        }
        int spans = 0, waits = 0;
        using var later = new ActivityListener
        {
            ShouldListenTo = source => source.Name == name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = _ => spans++
        };
        ActivitySource.AddActivityListener(later);
        using var meter = new MeterListener { InstrumentPublished = (instrument, subscriber) => { if (instrument.Meter.Name == name) subscriber.EnableMeasurementEvents(instrument); } };
        meter.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            waits++;
            Assert.Contains(new("coordination.provider", "redis"), tags.ToArray());
        });
        meter.Start();
        Report();
        Assert.Equal((1, 1), (spans, waits));
    }

    [Fact]
    public void ReferencesNoNewerDiagnosticSourceThanTheOldestHost()
    {
        // A Robot that already loaded its own copy cannot load a newer one. See docs/app-insights-exporter.md.
        var reference = typeof(LockScope).Assembly.GetReferencedAssemblies().Single(one => one.Name == "System.Diagnostics.DiagnosticSource");
        Assert.InRange(reference.Version!.Major, 1, 6);
    }

    private sealed class Probe(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }
}
