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

    [Theory]
    [InlineData("abcdefab-4642-4355-3000-2975abcdefab", "abcdefab-4642-4355-3000-2975abcdefab")]
    [InlineData("4111 1111 1111 1111", "411111******1111")]
    public void AnOrganizationIdKeepsDigitsThatLookLikeACardNumber(string id, string expected)
    {
        Assert.Null(Run(new Sequence { Activities = { new SuperInitialize { OrganizationId = id }, new Fixture() } }));
        Assert.Equal(expected, End.Text(TelemetryConventions.OrganizationId));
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

    // The second fault tells the framework that the handler has dealt with the first one.
    // That report arrives while the second action still waits for its own exception.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFaultInACatchAndTheOneItReplacesKeepTheirOwnTypes(bool caught)
    {
        Activity root = Catch(new StartProcess { Error = new TimeoutException() }, new StartProcess { Error = new ArithmeticException() });
        if (caught) root = Catch(root, new SendMail());
        Assert.Equal(caught ? null : typeof(ArithmeticException), Run(root)?.GetType());

        Assert.Equal(["process.start Faulted", "process.start Faulted", .. caught ? ["mail.send Closed"] : Array.Empty<string>()], Actions);
        Assert.Equal([typeof(TimeoutException).FullName, typeof(ArithmeticException).FullName],
            _memory.Actions[..2].Select(record => record.Text(ExceptionType)));
        Assert.Equal(caught ? ("run.completed", "Closed") : ("run.faulted", "Faulted"), (End.Kind(), End.Outcome()));
        Assert.Equal(caught ? null : typeof(ArithmeticException).FullName, End.Text(ExceptionType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachAttemptOfARetryIsRecordedWithItsException(bool succeeds)
    {
        var retry = new KeepTrying(new StartProcess { Error = new TimeoutException() }, attempts: 3, succeeds);
        Assert.Equal(succeeds ? null : typeof(TimeoutException), Run(new Sequence { Activities = { retry, new SendMail() } })?.GetType());

        Assert.Equal([.. Enumerable.Repeat("process.start Faulted", 3), .. succeeds ? ["mail.send Closed"] : Array.Empty<string>()], Actions);
        Assert.All(_memory.Actions[..3], record => Assert.Equal(typeof(TimeoutException).FullName, record.Text(ExceptionType)));
        Assert.Equal(succeeds ? ("run.completed", "Closed") : ("run.faulted", "Faulted"), (End.Kind(), End.Outcome()));
        Assert.Equal(succeeds ? null : typeof(TimeoutException).FullName, End.Text(ExceptionType));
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

    // The runtime also ends steps that it scheduled and never ran. A record would claim a read that did not happen.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepThatNeverRanLeavesNoRecord(bool fault)
    {
        Activity first = fault ? new Fixture { Action = _ => throw new TimeoutException() } : new GetRobotCredential();
        Activity root = new System.Activities.Statements.Parallel
        {
            CompletionCondition = true, Branches = { first, new GetRobotCredential(), new GetRobotCredential() }
        };
        Assert.Null(Run(fault ? Catch(root, new SendMail()) : root));
        Assert.Equal([fault ? "mail.send Closed" : "credential.read Closed"], Actions);
    }

    [Fact]
    public void AnUnhandledFaultRecordsOnlyTheSiblingsThatWereRunning()
    {
        string map = $$"""{"{{typeof(Scope).FullName}}":"http.request"}""";
        static Scope Request(string name) => new() { DisplayName = name, Body = new Delay { Duration = TimeSpan.FromMinutes(5) } };
        Assert.IsType<TimeoutException>(Run(new System.Activities.Statements.Parallel
        {
            Branches = { Request("Running"), new StartProcess { Error = new TimeoutException() }, Request("Never started") }
        }, map));
        Assert.Equal(["process.start StartProcess", "http.request Running"],
            _memory.Actions.Select(record => record.Kind() + " " + record.Step()));
        Assert.All(_memory.Actions, record => Assert.Equal("Faulted", record.Outcome()));
        // Only the step that failed has an exception of its own.
        Assert.Equal([typeof(TimeoutException).FullName, null], _memory.Actions.Select(record => record.Text(ExceptionType)));
    }

    [Fact]
    public void AStepWhoseInputCannotBeEvaluatedLeavesOnlyTheRunsFailure()
    {
        var request = new NetHttpRequest { RequestUrl = new InArgument<string>(_ => new Uri("not a url").Host) };
        Assert.IsType<UriFormatException>(Run(new Sequence { Activities = { request } }));
        Assert.Equal(["run.started", "run.faulted"], _memory.Records.Select(record => record.Kind()));
        Assert.Equal(typeof(UriFormatException).FullName, End.Text(ExceptionType));
    }

    // A dispatcher that starts in the middle of a run cannot tell whether the step ran before.
    [Fact]
    public async Task AStepThatStartedBeforeASuspensionIsRecordedWithoutADuration()
    {
        var store = new MemoryInstanceStore();
        string map = $$"""{"{{typeof(Scope).FullName}}":"http.request"}""";
        var root = new System.Activities.Statements.Parallel
        {
            CompletionCondition = true, Branches = { new Scope { Body = new Wait("Never") }, new Wait() }
        };
        WorkflowApplication Host(TaskCompletionSource idle, TaskCompletionSource unloaded) => new WorkflowApplication(root)
        {
            InstanceStore = store, Idle = _ => idle.TrySetResult(), Unloaded = _ => unloaded.TrySetResult()
        }.UseSuperExtensions(root, [Forwarder(_memory, map: map)]);

        var (idle, unloaded) = (Signal(), Signal());
        var first = Host(idle, unloaded);
        first.Run(Limit);
        await idle.Task.WaitAsync(Limit);
        first.Unload(Limit);
        await unloaded.Task.WaitAsync(Limit);
        Assert.Empty(_memory.Actions);

        unloaded = Signal();
        var second = Host(Signal(), unloaded);
        second.Load(first.Id, Limit);
        Assert.Equal(BookmarkResumptionResult.Success, second.ResumeBookmark(nameof(Wait), null, Limit));
        await unloaded.Task.WaitAsync(Limit);
        Assert.Equal(["http.request Canceled"], Actions);
        Assert.False(_memory.Actions[0].TryGetProperty(ActivityDurationMs, out _));
    }

    // CoreWF reports nothing more about a running step when the host aborts the instance.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAbortRecordsTheActionsThatWereRunning(bool terminate)
    {
        string map = $$"""{"{{typeof(Scope).FullName}}":"http.request"}""";
        var root = new Sequence
        {
            Activities =
            {
                new GetRobotCredential(),
                new Scope { DisplayName = "Outer", Body = new Scope { DisplayName = "Inner", Body = new Wait() } }, new SendMail()
            }
        };
        var (idle, done) = (Signal(), Signal());
        var app = new WorkflowApplication(root)
        {
            Idle = _ => idle.TrySetResult(), Aborted = _ => done.TrySetResult(), Unloaded = _ => done.TrySetResult()
        }.UseSuperExtensions(root, [Forwarder(_memory, map: map)]);
        app.Run(Limit);
        await idle.Task.WaitAsync(Limit);
        if (terminate) app.Terminate(new TimeoutException(), Limit);
        else app.Abort();
        await done.Task.WaitAsync(Limit);

        Assert.True(SpinWait.SpinUntil(() => _memory.Records.Length == 5, Limit));
        string outcome = terminate ? "Terminated" : "Aborted";
        Assert.Equal(["credential.read Closed", .. Enumerable.Repeat("http.request " + (terminate ? "Faulted" : outcome), 2)], Actions);
        Assert.Equal(terminate ? ["Inner", "Outer"] : ["Outer", "Inner"], _memory.Actions[1..].Select(record => record.Step()));
        Assert.All(_memory.Actions, record => Assert.True(record.GetProperty(ActivityDurationMs).GetDouble() >= 0));
        Assert.Equal(("run.completed", outcome), (End.Kind(), End.Outcome()));
    }

    // An input is cut to its limit when the step starts, so it can hold part of a credential that is resolved later.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnAbortedActionKeepsItsInputsUnlessACredentialBecameKnown(bool resolve, bool read)
    {
        const string variable = "SUPER_SIEM_TEST_ABORT";
        Environment.SetEnvironmentVariable(variable, "synthetic-credential");
        try
        {
            var root = new Scope
            {
                AssetName = "Portal",
                Body = new Sequence
                {
                    Activities =
                    {
                        new Fixture
                        {
#pragma warning disable SUPEREXP001
                            Action = context => _ = resolve
                                ? SuperExtensions.ConfigurationForRun(context).Resolve("Probe.Secret", secret: true, environmentVariable: variable) : null
#pragma warning restore SUPEREXP001
                        },
                        read ? new GetRobotCredential() : new Sequence(),
                        new Wait()
                    }
                }
            };
            var (idle, done) = (Signal(), Signal());
            var app = new WorkflowApplication(root) { Idle = _ => idle.TrySetResult(), Aborted = _ => done.TrySetResult() }
                .UseSuperExtensions(root, [Forwarder(_memory, captureInputs: true, $$"""{"{{typeof(Scope).FullName}}":"credential.read"}""")],
                    captureArguments: true);
            app.Run(Limit);
            await idle.Task.WaitAsync(Limit);
            app.Abort();
            await done.Task.WaitAsync(Limit);

            Assert.True(SpinWait.SpinUntil(() => _memory.Records.Length == (read ? 4 : 3), Limit));
            Assert.Equal("credential.read Aborted", Actions.Last());
            Assert.Equal(resolve || read ? null : "Portal", _memory.Actions[^1].Input("AssetName"));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    // A Robot attaches in the middle of the run and replays the earlier records.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(200, 3)]
    public void ARobotJobRecordsAnUnstartedStepOnlyWhenEarlierRecordsWereLost(int earlierSteps, int records)
    {
        using var job = new RobotJob();
        var root = new Sequence();
        for (int i = 0; i < earlierSteps; i++) root.Activities.Add(new Fixture());
        root.Activities.Add(new SuperInitialize());
        root.Activities.Add(new System.Activities.Statements.Parallel
        {
            CompletionCondition = true, Branches = { new GetRobotCredential(), new GetRobotCredential(), new GetRobotCredential() }
        });
        Assert.Null(job.Run(root));

        var actions = job.Records.Where(record => record.Kind() == "credential.read").ToArray();
        Assert.Equal(records, actions.Length);
        Assert.Equal("Closed", actions[0].Outcome());
        Assert.True(actions[0].TryGetProperty(ActivityDurationMs, out _));
        // Super cannot tell whether these two ran. The missing duration says so.
        Assert.All(actions[1..], record => Assert.Equal(("Canceled", false),
            (record.Outcome(), record.TryGetProperty(ActivityDurationMs, out _))));
    }

    [Theory]
    [InlineData(UnhandledExceptionAction.Abort, "Aborted", 103)]
    [InlineData(UnhandledExceptionAction.Cancel, "Canceled", 101)]
    [InlineData(UnhandledExceptionAction.Terminate, "Faulted", 102)]
    public async Task TheHostsDecisionAboutAFaultIsTheRunsOutcome(UnhandledExceptionAction decision, string outcome, int eventId)
    {
        var root = new Scope { Body = new StartProcess { Error = new TimeoutException() } };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root)
        {
            OnUnhandledException = _ => decision, Unloaded = _ => done.TrySetResult(), Aborted = _ => done.TrySetResult()
        };
        app.UseSuperExtensions(root, [Forwarder(_memory, map: $$"""{"{{typeof(Scope).FullName}}":"http.request"}""")]).Run(Limit);
        await done.Task.WaitAsync(Limit);

        Assert.True(SpinWait.SpinUntil(() => _memory.Records.Length == 4, Limit));
        // The step around the failure ends as the run does and has no exception of its own.
        Assert.Equal(["process.start Faulted", "http.request " + outcome], Actions);
        Assert.Equal([typeof(TimeoutException).FullName, null], _memory.Actions.Select(record => record.Text(ExceptionType)));
        Assert.Equal((outcome == "Faulted" ? "run.faulted" : "run.completed", outcome), (End.Kind(), End.Outcome()));
        Assert.Equal(typeof(TimeoutException).FullName, End.Text(ExceptionType));
        Assert.Equal(eventId, EventId(End));
    }

    // The ID of the record in the Windows event log and in ETW.
    private static int EventId(JsonElement record) =>
        SecurityLogEntry.From(new("Synthetic", new Dictionary<string, string> { ["Record"] = record.GetRawText() })).Id;

    // UiPath offers this activity to end a process that cannot continue. No exception of a step ends such a run.
    [Fact]
    public void AWorkflowThatTerminatesItselfIsNoOrdinaryCompletion()
    {
        Assert.NotNull(Run(new Sequence { Activities = { new GetRobotCredential(), new TerminateWorkflow { Reason = "private" } } }));
        Assert.Equal(("run.completed", "Terminated", 103), (End.Kind(), End.Outcome(), EventId(End)));
        Assert.DoesNotContain("private", _memory.Text);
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

    [Theory]
    [InlineData("Off", 0)]
    [InlineData("Errors", 1)]
    [InlineData("Span", 2)]
    public void TheCaptureLevelOverrideSelectsAutomaticRecords(string level, int records)
    {
        SecurityTestData.Run(new Sequence
        {
            Activities = { new GetRobotCredential(), new StartProcess { Error = new TimeoutException() } }
        }, [Forwarder(_memory)], new() { [SuperExtensionsSettingKeys.CaptureLevel] = level });
        Assert.Equal(records, _memory.Actions.Length);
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
            Enabled = true, Destinations = [new(() => new SinkPipeline(stuck, options)), new(_memory.Open)]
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

    // The guide promises one limit for all destinations. Each stuck one must not add its own wait to the run.
    [Fact]
    public void StuckDestinationsShareOneWaitInADeliveryTestAndAtTheEnd()
    {
        const int stuck = 16;
        using var release = new ManualResetEventSlim();
        var options = new SinkOptions { DiagnosticName = "Stuck", DrainTimeout = TimeSpan.FromMilliseconds(500) };
        SinkPipeline Open() => new(new Stuck(release), options);
        using var job = new RobotJob();
        List<bool> delivered = [];
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(job.Run(SecurityActivityTests.Test(delivered), new SecurityEventForwarder(new SecuritySettings
            {
                Enabled = true, Destinations = [.. Enumerable.Repeat(new SecurityDestination(Open), stuck), new(_memory.Open)]
            })));
            // The two waits need one second. If one of them took each destination in turn, it alone would need eight.
            Assert.InRange(clock.Elapsed, options.DrainTimeout, 10 * options.DrainTimeout);
        }
        finally { release.Set(); }
        Assert.Equal([false], delivered);
        Assert.Equal(["run.started", "test", "run.completed"], _memory.Records.Select(record => record.Kind()));
    }

    // A destination can gather records for a while. It must hear of the test before the job waits for another one.
    [Fact]
    public void ADeliveryTestAsksEveryDestinationBeforeItWaitsForOne()
    {
        using var both = new Barrier(2);
        var options = new SinkOptions { DiagnosticName = "Together", BatchDelay = TimeSpan.FromSeconds(30), DrainTimeout = Limit, MaxRetries = 0 };
        SinkPipeline Open() => new(new Together(both), options);
        using var job = new RobotJob();
        List<bool> delivered = [];
        Assert.Null(job.Run(SecurityActivityTests.Test(delivered), new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, Destinations = [new(Open), new(Open)]
        })));
        Assert.Equal([true], delivered);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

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

    // Neither of two destinations finishes a batch before the other one has started its own.
    private sealed class Together(Barrier both) : ISink
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            both.SignalAndWait(Limit / 3, CancellationToken.None) ? ValueTask.CompletedTask : throw new TimeoutException();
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
        public InArgument<string> AssetName { get; set; } = new();
        public Activity? Body { get; set; }
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    private sealed class Wait(string bookmark = nameof(Wait)) : NativeActivity
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark(bookmark, Resumed);
        // A saved bookmark can refer only to a method of its activity.
        private void Resumed(NativeActivityContext context, Bookmark bookmark, object value) { }
    }
}
