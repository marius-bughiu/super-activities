using System.Activities;
using System.Activities.Statements;
using System.Security;
using System.Text.Json;
using Super.Extensions;
using Super.TestFixtures;
using UiPath.Core.Activities;
using UiPath.Mail.SMTP.Activities;
using UiPath.Web.Activities.Http;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class ForwarderTests
{
    private readonly Memory _memory = new();

    private string[] Actions => [.. _memory.Actions.Select(record => record.Kind() + " " + record.Outcome())];
    private JsonElement End => _memory.Records[^1];

    private Exception? Run(Activity root, string? map = null, string? rules = null, string? volume = null)
    {
        var inputs = new Dictionary<string, string>();
        if (rules != null) inputs[SuperExtensionsSettingKeys.ActivityRules] = rules;
        if (volume != null) inputs[SuperExtensionsSettingKeys.VolumePolicy] = volume;
        return SecurityTestData.Run(root, [Forwarder(_memory, map: map)], inputs);
    }

    [Fact]
    public void UnclassifiedStepsProduceNoRecords()
    {
        var text = new Variable<string>();
        Assert.Null(Run(new Sequence
        {
            Variables = { text },
            Activities =
            {
                new Assign<string> { To = text, Value = "value" },
                new If { Condition = true, Then = new Sequence { Activities = { new WriteLine { Text = "" } } } },
                new Fixture()
            }
        }));
        Assert.Equal(["run.started", "run.completed"], _memory.Records.Select(record => record.Kind()));
    }

    [Fact]
    public void AnUnhandledFaultIsRecordedOnceWithItsTypeButNotItsMessage()
    {
        var error = Run(new Sequence
        {
            Activities = { new GetRobotCredential(), new StartProcess { Error = new InvalidOperationException("private-message") } }
        });
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(["credential.read Closed", "process.start Faulted"], Actions);
        Assert.Equal(typeof(InvalidOperationException).FullName, _memory.Actions[1].Text(ExceptionType));
        Assert.Equal(("run.faulted", "Faulted"), (End.Kind(), End.Outcome()));
        Assert.Equal(typeof(InvalidOperationException).FullName, End.Text(ExceptionType));
        Assert.DoesNotContain("private-message", _memory.Text);
    }

    // The framework reports whether a fault was handled only after the whole Catch body. A job that
    // hangs or dies there must not lose the record of the action that failed.
    [Fact]
    public void AHandledFaultIsRecordedBeforeItsHandlerEnds()
    {
        string[] seen = [];
        Assert.Null(Run(Catch(new StartProcess { Error = new TimeoutException() }, new Sequence
        {
            Activities =
            {
                new Delay { Duration = TimeSpan.FromMilliseconds(1) },
                new Fixture { Action = _ => { SpinWait.SpinUntil(() => _memory.Actions.Length > 0, Limit); seen = Actions; } }
            }
        })));
        Assert.Equal(["process.start Faulted"], seen);
        Assert.Equal(["process.start Faulted"], Actions);
        Assert.Equal(typeof(TimeoutException).FullName, _memory.Actions[0].Text(ExceptionType));
        Assert.Equal(("run.completed", "Closed"), (End.Kind(), End.Outcome()));
        Assert.Null(End.Text(ExceptionType));
    }

    [Fact]
    public void ARethrownFaultStaysOneRecord()
    {
        Assert.IsType<TimeoutException>(Run(Catch(new StartProcess { Error = new TimeoutException() }, new Rethrow())));
        Assert.Equal(["process.start Faulted"], Actions);
        Assert.Equal(typeof(TimeoutException).FullName, End.Text(ExceptionType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClassifiedScopeAroundTheFaultDoesNotClaimItsException(bool handled)
    {
        string map = $$"""{"{{typeof(Scope).FullName}}":"mcp.invoke"}""";
        Activity root = new Scope { Body = new StartProcess { Error = new TimeoutException() } };
        if (handled) root = Catch(root, new SendMail());
        Assert.Equal(handled ? null : typeof(TimeoutException), Run(root, map)?.GetType());

        // CoreWF cancels a scope whose child fault was caught outside it.
        Assert.Equal(handled ? ["process.start Faulted", "mcp.invoke Canceled", "mail.send Closed"]
            : ["process.start Faulted", "mcp.invoke Faulted"], Actions);
        Assert.Equal(typeof(TimeoutException).FullName, _memory.Actions[0].Text(ExceptionType));
        Assert.All(_memory.Actions[1..], record => Assert.Null(record.Text(ExceptionType)));
    }

    [Fact]
    public void ACanceledStepAndACanceledRunKeepTheirOutcome()
    {
        string map = $$"""{"{{typeof(Scope).FullName}}":"http.request"}""";
        Assert.Null(Run(new System.Activities.Statements.Parallel
        {
            CompletionCondition = true,
            Branches = { new Scope { Body = new Delay { Duration = TimeSpan.FromMinutes(5) } }, new Fixture() }
        }, map));
        Assert.Equal(["http.request Canceled"], Actions);
        Assert.Equal(("run.completed", "Closed"), (End.Kind(), End.Outcome()));
    }

    [Theory]
    [InlineData(UnhandledExceptionAction.Abort, "Aborted")]
    [InlineData(UnhandledExceptionAction.Cancel, "Canceled")]
    [InlineData(UnhandledExceptionAction.Terminate, "Faulted")]
    public async Task TheHostsDecisionAboutAFaultIsTheRunsOutcome(UnhandledExceptionAction decision, string outcome)
    {
        var root = new Sequence { Activities = { new StartProcess { Error = new TimeoutException() } } };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root)
        {
            OnUnhandledException = _ => decision, Unloaded = _ => done.TrySetResult(), Aborted = _ => done.TrySetResult()
        };
        app.UseSuperExtensions(root, [Forwarder(_memory)]).Run(Limit);
        await done.Task.WaitAsync(Limit);

        Assert.True(SpinWait.SpinUntil(() => _memory.Records.Length == 3, Limit));
        Assert.Equal(["process.start Faulted"], Actions);
        Assert.Equal((outcome == "Faulted" ? "run.faulted" : "run.completed", outcome), (End.Kind(), End.Outcome()));
        Assert.Equal(typeof(TimeoutException).FullName, End.Text(ExceptionType));
    }

    [Fact]
    public void LatencySamplingAndTheMinimumDurationKeepEveryRecord()
    {
        var root = new Sequence();
        for (int i = 0; i < 60; i++) root.Activities.Add(new GetRobotCredential { DisplayName = "Read " + i });
        Assert.Null(Run(root, volume: """{"slowest":0,"slowRunMs":0,"successPercent":0,"minDurationMs":86400000,"perJob":1}"""));
        Assert.Equal(Enumerable.Range(0, 60).Select(i => "Read " + i), _memory.Actions.Select(record => record.Step()));
    }

    [Theory]
    [InlineData("""{"exclude":["UiPath.Core.*"]}""", null)]
    [InlineData("""{"include":["UiPath.Mail.*"]}""", null)]
    [InlineData("""{"maxDepth":1}""", null)]
    [InlineData("""{"defaultLevel":"Off"}""", """[{"type":"UiPath.Mail.SMTP.Activities.SendMail","level":"Span"}]""")]
    [InlineData(null, """[{"type":"UiPath.Core.Activities.GetRobotCredential","level":"Off"}]""")]
    [InlineData(null, """[{"type":"UiPath.Core.Activities.GetRobotCredential","level":"Errors"}]""")]
    [InlineData(null, """[{"type":"UiPath.Core.Activities.GetRobotCredential","securityEvent":"off"}]""")]
    public void ActivityFiltersChooseWhichActionsAreRecorded(string? volume, string? rules)
    {
        Assert.Null(Run(new Sequence
        {
            Activities = { new Sequence { Activities = { new GetRobotCredential() } }, new SendMail() }
        }, volume: volume, rules: rules));
        Assert.Equal(["mail.send Closed"], Actions);
        Assert.Equal(2, _memory.Records.Length - _memory.Actions.Length);
    }

    [Fact]
    public void FiltersOnTypeAndDepthKeepAFailedActionButItsLevelCanTurnItOff()
    {
        var root = new Sequence
        {
            Activities = { new Sequence { Activities = { new StartProcess { Error = new TimeoutException() } } } }
        };
        const string narrow = """{"include":["UiPath.Mail.*"],"exclude":["UiPath.Core.*"],"maxDepth":1}""";
        Assert.NotNull(Run(root, volume: narrow));
        Assert.Equal(["process.start Faulted"], Actions);

        var silent = new Memory();
        Assert.NotNull(SecurityTestData.Run(root, [Forwarder(silent)], new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"type":"UiPath.Core.Activities.StartProcess","level":"Off"}]"""
        }));
        Assert.Equal(["run.started", "run.faulted"], silent.Records.Select(record => record.Kind()));
    }

    [Theory]
    [InlineData("""{"perJob":0}""", null)]
    [InlineData(null, "[{}]")]
    public void AnInvalidFilterWithholdsActionsAndKeepsTheRunRecords(string? volume, string? rules)
    {
        var root = new Sequence { Activities = { new GetRobotCredential(), new StartProcess { Error = new TimeoutException() } } };
        Assert.IsType<TimeoutException>(Run(root, volume: volume, rules: rules));
        Assert.Equal(["run.started", "run.faulted"], _memory.Records.Select(record => record.Kind()));
    }

    [Fact]
    public void AStepsRuleOutranksTheMapAndTheMapOutranksTheDefaults()
    {
        var steps = new Sequence
        {
            Activities =
            {
                new Fixture { DisplayName = "Upload" }, new Fixture { DisplayName = "Ask model" }, new Fixture { DisplayName = "Skip" },
                new StartProcess(), new SendMail(), new Generic<string>()
            }
        };
        string map = $$"""
            {"{{typeof(Fixture).FullName}}":"http.request","UiPath.Core.Activities.StartProcess":"off",
             "UiPath.Mail.SMTP.Activities.SendMail":"process.start","{{typeof(Generic<>).FullName}}":"file.write"}
            """;
        Assert.Null(Run(steps, map, """
            [{"displayName":"Ask model","securityEvent":"mcp.invoke"},{"displayName":"Skip","securityEvent":"off"}]
            """));
        Assert.Equal(["http.request", "mcp.invoke", "process.start", "file.write"], _memory.Actions.Select(record => record.Kind()));
        Assert.Equal(typeof(Generic<>).FullName, _memory.Actions[3].Text(ActivityClrType));
    }

    [Fact]
    public async Task ConcurrentRunsThatShareAnExtensionKeepTheirRecordsApart()
    {
        var forwarder = Forwarder(_memory);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() => Assert.Null(SecurityTestData.Run(new Sequence
        {
            Activities = { new GetRobotCredential { DisplayName = "Worker " + i }, new SendMail { DisplayName = "Worker " + i } }
        }, [forwarder])))));

        Assert.Equal(12, _memory.Opened);
        var runs = _memory.Records.GroupBy(record => record.Text(WorkflowInstanceId)).ToArray();
        Assert.Equal(12, runs.Length);
        Assert.All(runs, run =>
        {
            Assert.Equal(["run.started", "credential.read", "mail.send", "run.completed"], run.Select(record => record.Kind()));
            Assert.Equal(run.ElementAt(1).Step(), run.ElementAt(2).Step());
        });
        Assert.Equal(12, _memory.Actions.Select(record => record.Step()).Distinct().Count());
    }

    [Fact]
    public void InitializingAgainKeepsEarlierRecordsAndRepeatsNone()
    {
        Assert.Null(Run(new Sequence
        {
            Activities =
            {
                new GetRobotCredential { DisplayName = "Before" },
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle | WorkflowEvents.Faults },
                new GetRobotCredential { DisplayName = "After" }
            }
        }));
        Assert.Equal(["Before", "After"], _memory.Actions.Select(record => record.Step()));
        Assert.Single(_memory.Records, record => record.Kind() == "run.started");
        Assert.Single(_memory.Records, record => record.Kind() == "run.completed");
        Assert.Distinct(_memory.Records.Select(record => record.Text(Security + "id")));
    }

    [Fact]
    public async Task ASuspendedRunReleasesItsDestinationAndContinuesAfterReload()
    {
        var store = new MemoryInstanceStore();
        var root = new Sequence
        {
            Activities = { new GetRobotCredential { DisplayName = "Before" }, new Wait(), new SendMail { DisplayName = "After" } }
        };
        WorkflowApplication Host(TaskCompletionSource idle, TaskCompletionSource unloaded) => new WorkflowApplication(root)
        {
            InstanceStore = store, Idle = _ => idle.TrySetResult(), Unloaded = _ => unloaded.TrySetResult()
        }.UseSuperExtensions(root, [Forwarder(_memory)]);
        static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        var (idle, unloaded) = (Signal(), Signal());
        var first = Host(idle, unloaded);
        first.Run(Limit);
        await idle.Task.WaitAsync(Limit);
        first.Unload(Limit);
        await unloaded.Task.WaitAsync(Limit);
        // Unloading drains the queue, so a collector can read these records while the job is suspended.
        Assert.Equal(["run.started", "credential.read"], _memory.Records.Select(record => record.Kind()));

        unloaded = Signal();
        var second = Host(Signal(), unloaded);
        second.Load(first.Id, Limit);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(nameof(Wait), null, Limit));
        await unloaded.Task.WaitAsync(Limit);
        Assert.Equal(2, _memory.Opened);
        Assert.Equal(["Before", "After"], _memory.Actions.Select(record => record.Step()));
        Assert.Equal(("run.completed", "Closed"), (End.Kind(), End.Outcome()));
        Assert.Single(_memory.Records.Select(record => record.Text(WorkflowInstanceId)).Distinct());
    }

    [Fact]
    public void AStuckDestinationDelaysNeitherTheStepsNorAnotherDestination()
    {
        using var release = new ManualResetEventSlim();
        var stuck = new Stuck(release);
        var options = new SinkOptions { DiagnosticName = "Stuck", Capacity = 1, BatchSize = 1, DrainTimeout = TimeSpan.FromMilliseconds(50) };
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, Destinations = [() => new SinkPipeline(stuck, options), _memory.Open]
        });
        var root = new Sequence();
        for (int i = 0; i < 20; i++) root.Activities.Add(new GetRobotCredential());
        try
        {
            Assert.Null(SecurityTestData.Run(root, [forwarder]));
            Assert.Equal(20, _memory.Actions.Length);
        }
        finally { release.Set(); }
    }

    private static TryCatch Catch(Activity source, Activity handler) => new()
    {
        Try = source,
        Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = handler } } }
    };

    private sealed class Stuck(ManualResetEventSlim release) : ISink
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            release.Wait(CancellationToken.None);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Fixture : CodeActivity
    {
        internal Action<CodeActivityContext>? Action { get; init; }
        protected override void Execute(CodeActivityContext context) => Action?.Invoke(context);
    }

    private sealed class Generic<T> : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class Scope : NativeActivity
    {
        public Activity? Body { get; set; }
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    private sealed class Wait : NativeActivity
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark(nameof(Wait), Resumed);
        // A saved bookmark can refer only to a method of its activity.
        private void Resumed(NativeActivityContext context, Bookmark bookmark, object value) { }
    }
}
