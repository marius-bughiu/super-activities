using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Data;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Json.Activities;
using Super.TestFixtures;
using UiPath.Core;
using UiPath.Core.Activities;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Diagnostics.Activities.Tests;

public sealed class RunSummaryTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly string Schema =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "run-summary", "1.0.0.schema.json"));
    private readonly Receiver _sink = new();

    public void Dispose() => _sink.Dispose();

    [Fact]
    public void TheCountsMatchTheRecordsOfTheRuntime()
    {
        var root = Job();
        var raw = new RawRecords();
        Run(root, raw: raw);

        var summary = Summary();
        var counts = summary.GetProperty("activities"u8);
        Assert.Equal(raw.Count(ActivityStates.Executing), Number(counts, "executed"));
        Assert.Equal(raw.Count(ActivityStates.Closed), Number(counts, "closed"));
        Assert.Equal(raw.Count(ActivityStates.Faulted), Number(counts, "faulted"));
        Assert.Equal(raw.Count(ActivityStates.Canceled), Number(counts, "canceled") + Number(counts, "notStarted"));
        Assert.True(Number(counts, "faulted") > 0 && Number(counts, "canceled") > 0);
        Assert.Equal(0, Number(counts, "hidden"));
        Assert.Equal(("Closed", false, false, 1), (summary.GetProperty("outcome"u8).GetString(), summary.GetProperty("partial"u8).GetBoolean(),
            summary.GetProperty("gaps"u8).GetBoolean(), summary.GetProperty("segment"u8).GetInt32()));
        Assert.False(summary.GetProperty("suspended"u8).GetBoolean());
        Assert.True(summary.GetProperty("available"u8).GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""[{"displayName":"Broken","level":"Off"}]""")]
    public void ATestRecordingHasTheSameActivities(string? rules)
    {
        string? json = null;
        var root = Job();
        root.Activities.Add(new GetRunSummary());
        root.Activities.Add(new GetFlightRecorder());
        new WorkflowInvoker(root).UseSuperExtensions(root,
            [FlightRecorderExtension.CreateTestProfile(text => json = text), new RunSummaryExtension(new(true)), _sink],
            projectSettings: rules == null ? null : new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.ActivityRules] = rules })).Invoke(Limit);

        var summary = Summary();
        var counts = summary.GetProperty("activities"u8);
        using var document = JsonDocument.Parse(json!);
        var recording = document.RootElement;
        var steps = recording.GetProperty("transitions"u8).EnumerateArray().ToArray();
        int Recorded(string state) => steps.Count(step => step.GetProperty("state"u8).GetString() == state);
        // Each hidden step has a start and an end. The recording leaves them out and says so. The summary counts them.
        int hidden = Number(counts, "hidden");
        Assert.Equal(rules == null ? 0 : 1, hidden);
        Assert.Equal((2 * hidden, hidden == 0), (Number(recording, "dropped"), recording.GetProperty("complete"u8).GetBoolean()));
        Assert.Equal(Number(counts, "executed"), Recorded(ActivityStates.Executing) + hidden);
        Assert.Equal(Number(counts, "closed"), Recorded(ActivityStates.Closed));
        Assert.Equal(Number(counts, "faulted"), Recorded(ActivityStates.Faulted) + hidden);
        Assert.Equal(Number(counts, "canceled") + Number(counts, "notStarted"), Recorded(ActivityStates.Canceled));
        Assert.False(summary.GetProperty("gaps"u8).GetBoolean());
        // Both name the same steps with the same times.
        var times = steps.Where(step => step.GetProperty("durationMs"u8).ValueKind == JsonValueKind.Number)
            .ToDictionary(step => step.GetProperty("instanceId"u8).GetString()!);
        Assert.All(summary.GetProperty("slowest"u8).EnumerateArray(), item =>
        {
            var step = times[item.GetProperty("instanceId"u8).GetString()!];
            Assert.Equal(Name(step), Name(item));
            Assert.Equal(step.GetProperty("durationMs"u8).GetDouble(), item.GetProperty("durationMs"u8).GetDouble(), 3);
        });
        Assert.Contains("Get Run Summary", steps.Select(Name));
    }

    [Fact]
    public void TheSlowestStepsAreOrderedByTheTimesOfTheirRecords()
    {
        var raw = new RawRecords();
        Run(Job(), new(true, Slowest: 4), raw: raw);

        var slowest = Summary().GetProperty("slowest"u8).EnumerateArray().ToArray();
        Assert.Equal(4, slowest.Length);
        // Parallel branches count on their own. A step that loads code for the first time can take longer on a busy machine.
        Assert.Equal(["Slow", "Middle"], slowest.Select(Name).Where(name => name is "Slow" or "Middle"));
        // The Sequence, the loop and Parallel itself are containers.
        Assert.DoesNotContain(slowest, item => Name(item) is "Main" or "Parallel");
        var durations = slowest.Select(item => item.GetProperty("durationMs"u8).GetDouble()).ToArray();
        Assert.Equal(durations.OrderDescending(), durations);
        foreach (var item in slowest)
        {
            var (start, end) = raw.Times[item.GetProperty("instanceId"u8).GetString()!];
            Assert.Equal(start, item.GetProperty("startTime"u8).GetDateTime());
            Assert.Equal((end - start).TotalMilliseconds, item.GetProperty("durationMs"u8).GetDouble(), 3);
        }
    }

    [Fact]
    public void NoContainerIsAmongTheSlowestWhateverRunsInIt()
    {
        var state = new State { DisplayName = "Transaction", Entry = new TypedStep { DisplayName = "Typed entry" } };
        var end = new State { DisplayName = "End", IsFinal = true };
        // One transition waits for its trigger and the other one has none.
        state.Transitions.Add(new() { Trigger = new Delay { DisplayName = "Trigger", Duration = TimeSpan.FromMilliseconds(60) }, To = end, Condition = false });
        state.Transitions.Add(new() { To = end });
        // The class that Studio writes. Its content belongs to its implementation.
        var root = new DynamicActivity
        {
            DisplayName = "Main",
            Implementation = () => new Sequence
            {
                DisplayName = "Body",
                Activities =
                {
                    new StateMachine { DisplayName = "Machine", InitialState = state, States = { state, end } },
                    new Sequence { DisplayName = "Typed only", Activities = { new TypedStep { DisplayName = "Typed step" } } },
                    new If { DisplayName = "Typed branch", Condition = true, Then = new TypedStep { DisplayName = "Typed then" } },
                    new Pick
                    {
                        Branches = { new PickBranch { Trigger = new WaitForSignal { DisplayName = "Lost" } }, new PickBranch { Trigger = Work("Won") } }
                    },
                    // A step that takes its input from an expression is no container, even if the expression is a step.
                    new Step { DisplayName = "Typed input", Text = new InArgument<string>(new TypedStep { DisplayName = "Value" }) }
                }
            }
        };
        Run(root, new(true, Slowest: SummarySettings.MaxSlowest));
        var slowest = Summary().GetProperty("slowest"u8).EnumerateArray().Select(Name).ToArray();
        Assert.Equal(["Lost", "Trigger", "Typed entry", "Typed input", "Typed step", "Typed then", "Value", "Won"], slowest.Order());
    }

    [Fact]
    public void AWorkflowOfOneStepListsThatStep()
    {
        Run(Work("Only"));
        Assert.Equal("Only", Name(Assert.Single(Summary().GetProperty("slowest"u8).EnumerateArray())));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReadingBeforeTheEndIsPartialAndDoesNotChangeTheRecord(bool sinkFails)
    {
        _sink.Fails = sinkFails;
        var seen = new List<Reading>();
        Run(new Sequence { Activities = { Work("First"), Read(seen), Work("Second") } });

        var reading = Assert.Single(seen);
        Assert.True(reading.Partial && reading.Available);
        var partial = Check(reading.Json);
        Assert.True(partial.GetProperty("partial"u8).GetBoolean());
        Assert.Equal(JsonValueKind.Null, partial.GetProperty("outcome"u8).ValueKind);
        Assert.Contains("First", partial.GetProperty("slowest"u8).EnumerateArray().Select(Name));
        Assert.Equal(["Section", "Name", "Value", "Detail"], reading.Table.Columns.Cast<DataColumn>().Select(column => column.ColumnName));
        Assert.Equal("True", Row(reading.Table, "Run", "Partial")["Detail"]);
        Assert.Equal((double)Number(partial.GetProperty("activities"u8), "executed"), Row(reading.Table, "Activities", "Executed")["Value"]);
        Assert.Contains(reading.Table.Rows.Cast<DataRow>(), row => row["Section"] is "Slowest (ms)" && row["Name"] is "First");
        Assert.Contains(reading.Table.Rows.Cast<DataRow>(), row => row["Section"] is "Sink" && row["Name"] is "Receiver dropped");

        // The record still arrives once and has the rest.
        var complete = Summary();
        Assert.False(complete.GetProperty("partial"u8).GetBoolean());
        Assert.True(Number(complete.GetProperty("activities"u8), "executed") > Number(partial.GetProperty("activities"u8), "executed"));
    }

    [Fact]
    public void AWorkflowWithoutASummaryGetsZerosAndNoFailure()
    {
        AssertEmpty(WorkflowInvoker.Invoke(new GetRunSummary()));
        var unbound = new GetRunSummary { Json = null, Table = null, Partial = null, Available = null };
        WorkflowInvoker.Invoke(unbound);

        // The same with a run whose summary is off.
        var seen = new List<Reading>();
        Run(new Sequence { Activities = { Work("Step"), Read(seen) } }, SummarySettings.Off);
        AssertEmpty(new Dictionary<string, object>
        {
            ["Json"] = Assert.Single(seen).Json, ["Table"] = seen[0].Table, ["Partial"] = seen[0].Partial, ["Available"] = seen[0].Available
        });
        Assert.Empty(_sink.Records);

        static void AssertEmpty(IDictionary<string, object> result)
        {
            Assert.False((bool)result["Available"]);
            Assert.True((bool)result["Partial"]);
            var json = Check((string)result["Json"]);
            Assert.False(json.GetProperty("available"u8).GetBoolean());
            Assert.Equal(0, Number(json.GetProperty("activities"u8), "executed"));
            Assert.Equal("False", Row((DataTable)result["Table"], "Run", "Available")["Detail"]);
        }
    }

    [Theory]
    [InlineData("""{"successPercent":0}""", null)]
    [InlineData("""{"successPercent":100,"minDurationMs":60000}""", null)]
    [InlineData(null, "Errors")]
    [InlineData(null, "Summary")]
    [InlineData(null, "Off")]
    [InlineData("not a policy", null)]
    public void VolumeAndLevelSettingsDoNotChangeTheCounts(string? policy, string? level)
    {
        var values = new Dictionary<string, object>();
        if (policy != null) values[SuperExtensionsSettingKeys.VolumePolicy] = policy;
        if (level != null) values[SuperExtensionsSettingKeys.CaptureLevel] = level;
        var raw = new RawRecords();
        Run(Loop(20), settings: values, raw: raw);

        var summary = Summary();
        var counts = summary.GetProperty("activities"u8);
        Assert.Equal(raw.Count(ActivityStates.Executing), Number(counts, "executed"));
        Assert.Equal(raw.Count(ActivityStates.Closed), Number(counts, "closed"));
        Assert.True(raw.Count(ActivityStates.Closed) > 40);
        // The detail did not reach the sink. The summary did.
        Assert.True(_sink.Activities < 15, $"{_sink.Activities} events");
        bool hidden = level is "Summary" or "Off" || policy == "not a policy";
        Assert.Equal(hidden ? raw.Count(ActivityStates.Executing) : 0, Number(counts, "hidden"));
        Assert.Equal(level != null || hidden, summary.GetProperty("slowest"u8).GetArrayLength() == 0);
    }

    [Fact]
    public void AHiddenActivityIsCountedWithoutItsNameOrItsException()
    {
        var rules = """[{"displayName":"Secret*","level":"Off"}]""";
        Run(new Sequence { Activities = { Recover(new Fail(new InvalidOperationException("hidden-message")) { DisplayName = "Secret payroll" }), Work("Open") } },
            new(true, Messages: true), new() { [SuperExtensionsSettingKeys.ActivityRules] = rules });

        var record = Assert.Single(_sink.Records);
        Assert.DoesNotContain("Secret payroll", record);
        Assert.DoesNotContain("hidden-message", record);
        var exceptions = Summary().GetProperty("exceptions"u8);
        Assert.Equal((1, 1, 0), (Number(exceptions, "handled"), Number(exceptions, "withheld"), exceptions.GetProperty("groups"u8).GetArrayLength()));
        Assert.Equal(1, Number(Summary().GetProperty("activities"u8), "hidden"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheDeliveryCountersEqualTheStatusAtTheEndOfTheRun(bool slow, bool full)
    {
        // Every second batch fails for good. A small queue also rejects events.
        using var sink = new Receiver(new() { DiagnosticName = "Receiver", Capacity = full ? 2 : 100, MaxRetries = 0, BatchDelay = TimeSpan.Zero })
        {
            FailActivities = true, Delay = TimeSpan.FromMilliseconds(slow ? 20 : 0)
        };
        var end = new EndStatus();
        var root = Loop(20);
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(new(true)), sink, end],
            projectSettings: new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}""" }));
        job.Invoke(Limit);

        var health = Check(Assert.Single(sink.Records)).GetProperty("health"u8);
        var final = end.Status;
        var status = Assert.Single(final.Sinks);
        var reported = Assert.Single(health.GetProperty("sinks"u8).EnumerateArray());
        Assert.Equal("Receiver", reported.GetProperty("name"u8).GetString());
        Assert.Equal(status.Dropped, Number(reported, "dropped"));
        Assert.Equal(status.Failed, Number(reported, "failed"));
        Assert.True(status.Failed > 0);
        if (full && slow) Assert.True(status.Dropped > 0);
        Assert.Equal(0, Number(reported, "pending"));
        // The record itself is the only later event.
        Assert.Equal(status.Accepted, Number(reported, "accepted") + 1);
        Assert.Equal(final.ExtensionErrors, Number(health, "extensionErrors"));
        Assert.Equal(final.DispatcherErrors, Number(health, "dispatcherErrors"));
        Assert.Equal(final.Volume.Selected, Number(health.GetProperty("volume"u8), "selected"));
        Assert.Equal(final.Volume.OverflowDropped, Number(health.GetProperty("volume"u8), "overflowDropped"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EventsThatAnExtensionSendsAtTheEndOfTheRunAreCounted(bool onCompletion)
    {
        using var sink = new Receiver(new() { DiagnosticName = "Receiver", MaxRetries = 0, BatchDelay = TimeSpan.Zero }) { FailActivities = true };
        void Send(ExtensionDispatchTrackingParticipant owner) =>
            owner.TryPublishRecord(new SinkEvent("activity", new Dictionary<string, string> { ["Record"] = "{}" }));
        // An extension can also hold an event back until its binding ends.
        var end = onCompletion ? new EndStatus(Send) : new EndStatus(finish: Send);
        var root = Work("Step");
        new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(new(true)), sink, end]).Invoke(Limit);

        var reported = Assert.Single(Check(Assert.Single(sink.Records)).GetProperty("health"u8).GetProperty("sinks"u8).EnumerateArray());
        var status = Assert.Single(end.Status.Sinks);
        Assert.True(status.Failed > 1);
        Assert.Equal((status.Accepted - 1, status.Failed, 0), (Number(reported, "accepted"), Number(reported, "failed"), Number(reported, "pending")));
        // As without a summary, the activities have left when the extension hears of the end.
        Assert.Equal(0, end.AtCompletion!.Sinks[0].Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeadSinkHoldsTheJobForOneDrainTimeoutOnly(bool sendsAtTheEnd)
    {
        using var sink = new Receiver(new() { DiagnosticName = "Receiver", BatchDelay = TimeSpan.Zero, DrainTimeout = TimeSpan.FromMilliseconds(1500) })
        {
            Delay = Timeout.InfiniteTimeSpan
        };
        var end = new EndStatus(owner => _ = sendsAtTheEnd &&
            owner.TryPublishRecord(new SinkEvent("activity", new Dictionary<string, string> { ["Record"] = "{}" })));
        var root = Work("Step");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(new(true)), sink, end]).Invoke(Limit);
        Assert.InRange(clock.ElapsedMilliseconds, 1400, 2900);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExceptionsAreGroupedByTypeAndSourceWithinALimit(bool messages)
    {
        var root = new Sequence();
        root.Activities.Add(Recover(Repeat(3, new Sequence { Activities = { Recover(new Fail(new TimeoutException("Slow answer")) { DisplayName = "Call" }) } })));
        root.Activities.Add(Recover(new Fail(new BusinessRuleException("No amount")) { DisplayName = "Check" }));
        for (int i = 0; i < RunTotals.MaxGroups; i++) root.Activities.Add(Recover(new Fail(new IOException()) { DisplayName = $"File {i}" }));
        root.Activities.Add(new Fail(new InvalidOperationException("Stop")) { DisplayName = "End" });
        Assert.Throws<InvalidOperationException>(() => Run(root, new(true, Messages: messages)));

        var summary = Summary();
        Assert.Equal("Faulted", summary.GetProperty("outcome"u8).GetString());
        var exceptions = summary.GetProperty("exceptions"u8);
        Assert.True(exceptions.GetProperty("observed"u8).GetBoolean());
        Assert.Equal((14, 1, 0), (Number(exceptions, "handled"), Number(exceptions, "unhandled"), Number(exceptions, "undecided")));
        var groups = exceptions.GetProperty("groups"u8).EnumerateArray().ToArray();
        Assert.Equal(RunTotals.MaxGroups, groups.Length);
        Assert.Equal(3, Number(exceptions, "other"));
        Assert.Equal((typeof(TimeoutException).FullName, "Call", "System", 3), (groups[0].GetProperty("exceptionType"u8).GetString(),
            Name(groups[0]), groups[0].GetProperty("kind"u8).GetString(), Number(groups[0], "handled")));
        Assert.Contains(groups, group => group.GetProperty("kind"u8).GetString() == "Business" && Name(group) == "Check");
        Assert.Equal(messages ? "Slow answer" : null, groups[0].GetProperty("message"u8).GetString());
    }

    [Fact]
    public void WithoutFaultRecordsTheSummarySaysSo()
    {
        // The attached path collects the events that Super Initialize names.
        var robot = SummaryRobot.Create();
        var seen = new List<Reading>();
        var root = new Sequence { Activities = { new SuperInitialize(), Recover(new Fail(new IOException()) { DisplayName = "Read" }), Read(seen) } };
        robot.Invoke(root);
        var summary = Check(Assert.Single(seen).Json);
        Assert.True(seen[0].Available);
        Assert.False(summary.GetProperty("exceptions"u8).GetProperty("observed"u8).GetBoolean());
        Assert.Equal(1, Number(summary.GetProperty("activities"u8), "faulted"));
        Assert.Equal(1, Number(summary, "segment"));
        Assert.DoesNotContain(robot.Messages, line => line.Contains("SUPER-D010"));

        // Selecting the faults there fills the groups.
        robot = SummaryRobot.Create();
        ((SuperInitialize)root.Activities[0]).AdditionalEvents = WorkflowEvents.Faults;
        robot.Invoke(root);
        Assert.True(Check(seen[1].Json).GetProperty("exceptions"u8).GetProperty("observed"u8).GetBoolean());
    }

    [Theory]
    [InlineData("Super.Diagnostics.RunSummary.Enabled", "false", false, false)]
    [InlineData("Super.Diagnostics.RunSummary.MaxSlowest", "many", false, true)]
    [InlineData("Super.Diagnostics.RunSummary.MaxSlowest", "0", true, false)]
    [InlineData("Super.Diagnostics.RunSummary.Enabled", "asset:Missing", false, true)]
    public void SettingsCanTurnTheSummaryOff(string key, string value, bool available, bool warns)
    {
        var seen = new List<Reading>();
        var robot = SummaryRobot.Create();
        var configuration = new Dictionary<string, string> { [key] = value };
        robot.Invoke(new Sequence
        {
            Activities =
            {
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => configuration) }, Work("Step"), Read(seen)
            }
        });
        Assert.Equal(available, Assert.Single(seen).Available);
        Assert.Equal(0, Check(seen[0].Json).GetProperty("slowest"u8).GetArrayLength());
        Assert.Equal(warns, robot.Messages.Any(line => line.Contains("SUPER-D014")));
    }

    [Fact]
    public void TheDisableListAlsoCoversTheSummary()
    {
        var seen = new List<Reading>();
        try
        {
            Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", typeof(RunSummaryExtension).FullName);
            SummaryRobot.Create().Invoke(new Sequence { Activities = { new SuperInitialize(), Work("Step"), Read(seen) } });
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null); }
        Assert.False(Assert.Single(seen).Available);
    }

    [Fact]
    public void RetriesAreTheAttemptsAfterTheFirst()
    {
        Activity Scope(int attempts) => new RetryScope
        {
            Attempts = attempts, ActivityBody = new ActivityAction { Handler = new Sequence { Activities = { Work("Attempt") } } }
        };
        // Two runs of a scope with three attempts, one at a time and at the same time, and one without a retry.
        Run(new Sequence { Activities = { Repeat(2, Scope(3)), new ParallelForEach<int> {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }), Body = new ActivityAction<int> { Handler = Scope(3) } }, Scope(1), Scope(0) } });
        Assert.Equal(2 * 2 + 2 * 2, Number(Summary().GetProperty("activities"u8), "retried"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AScopeThatFailsBeforeItsFirstAttemptHidesNoRetry(bool first)
    {
        var item = new DelegateInArgument<bool>();
        // Both branches share one definition. The delay lets the other branch start between two attempts.
        Run(new ParallelForEach<bool>
        {
            Values = new InArgument<IEnumerable<bool>>(_ => new[] { first, !first }),
            Body = new ActivityAction<bool>
            {
                Argument = item,
                Handler = Recover(new RetryScope
                {
                    Attempts = 3, Invalid = item,
                    ActivityBody = new ActivityAction { Handler = new Delay { Duration = TimeSpan.FromMilliseconds(20) } }
                })
            }
        });
        var counts = Summary().GetProperty("activities"u8);
        Assert.Equal(2, Number(counts, "retried"));
        Assert.True(Number(counts, "faulted") > 0);
    }

    // The runtime reports no start for an activity whose input fails.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnAttemptWhoseInputFailsIsAnAttempt(int failures)
    {
        int calls = 0;
        Func<TimeSpan> duration = () => ++calls > failures ? TimeSpan.Zero : throw new InvalidOperationException("Synthetic error");
        Run(new RetryScope
        {
            Attempts = 3, ActivityBody = new ActivityAction { Handler = new Delay { Duration = new InArgument<TimeSpan>(_ => duration()) } }
        });
        var counts = Summary().GetProperty("activities"u8);
        // The stand-in always makes three attempts.
        Assert.Equal((2, failures), (Number(counts, "retried"), Number(counts, "notStarted")));
    }

    [Fact]
    public void TransactionsAreCountedByTheStatusInTheirDefinition()
    {
        Activity Set(ProcessingStatus status, ErrorType error = ErrorType.Business, string? reason = null) =>
            new SetTransactionStatus { Status = status, ErrorType = error, Reason = reason ?? "reference INV-1" };
        Run(new Sequence
        {
            Activities =
            {
                Repeat(3, Set(ProcessingStatus.Successful)), Set(ProcessingStatus.Failed), Set(ProcessingStatus.Failed, ErrorType.Application),
                // The status was not set, so it does not count.
                Recover(Set(ProcessingStatus.Successful, reason: "offline"))
            }
        });
        var transactions = Summary().GetProperty("transactions"u8);
        Assert.Equal((3, 1, 1, 0), (Number(transactions, "successful"), Number(transactions, "failedBusiness"),
            Number(transactions, "failedApplication"), Number(transactions, "unknown")));
        Assert.DoesNotContain("INV-1", Assert.Single(_sink.Records));
    }

    [Fact]
    public void AStatusArgumentCountsIfItIsAConstant()
    {
        static TransactionResult Read(InArgument<ProcessingStatus>? status, InArgument<ErrorType>? error = null) =>
            StepProfile.ReadTransaction(new DynamicStatus { Status = status, ErrorType = error });
        Assert.Equal(TransactionResult.Successful, Read(new(ProcessingStatus.Successful)));
        Assert.Equal(TransactionResult.FailedBusiness, Read(new(ProcessingStatus.Failed), new(ErrorType.Business)));
        Assert.Equal(TransactionResult.FailedApplication, Read(new(ProcessingStatus.Failed), new(ErrorType.Application)));
        Assert.Equal(TransactionResult.Successful, Read(new(Code<ProcessingStatus>("ProcessingStatus.Successful"))));
        Assert.Equal(TransactionResult.FailedApplication, Read(new(Code<ProcessingStatus>("UiPath.Core.ProcessingStatus.Failed")),
            new(Code<ErrorType>("UiPath.Core.Activities.ErrorType.Application"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(Code<ProcessingStatus>("If(ok, ProcessingStatus.Successful, ProcessingStatus.Failed)"))));
        // The end of an expression can look like a constant.
        Assert.Equal(TransactionResult.Unknown, Read(new(CSharp(
            "ok ? UiPath.Core.ProcessingStatus.Failed : UiPath.Core.ProcessingStatus.Successful"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(CSharp("ok?ProcessingStatus.Failed:ProcessingStatus.Successful"))));
        Assert.Equal(TransactionResult.Successful, Read(new(CSharp(" global::UiPath.Core.ProcessingStatus.Successful "))));
        Assert.Equal(TransactionResult.Successful, Read(new(Code<ProcessingStatus>("Global.UiPath.Core.ProcessingStatus.Successful"))));
        // Visual Basic ignores the case of a name and C# does not.
        Assert.Equal(TransactionResult.FailedBusiness, Read(new(Code<ProcessingStatus>("uipath.core.processingstatus.FAILED")),
            new(Code<ErrorType>("errortype.business"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(CSharp("processingstatus.successful"))));
        // The value of a variable can be any other one, even if its property is called like the type.
        foreach (var text in new[] { "config.Successful", "config.ProcessingStatus.Successful", "Core.ProcessingStatus.Successful" })
        {
            Assert.Equal(TransactionResult.Unknown, Read(new(Code<ProcessingStatus>(text))));
            Assert.Equal(TransactionResult.Unknown, Read(new(CSharp(text))));
        }
        Assert.Equal(TransactionResult.Unknown, Read(new(CSharp("global::ProcessingStatus.Successful"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(Code<ProcessingStatus>("ProcessingStatus.Skipped"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(new Variable<ProcessingStatus>("status"))));
        Assert.Equal(TransactionResult.Unknown, Read(new(_ => ProcessingStatus.Successful)));
        Assert.Equal(TransactionResult.Unknown, Read(new(ProcessingStatus.Failed)));
        Assert.Equal(TransactionResult.Unknown, Read(null));

        static Activity<T> Code<T>(string text) => new Microsoft.VisualBasic.Activities.VisualBasicValue<T>(text);
        static Activity<ProcessingStatus> CSharp(string text) => new Microsoft.CSharp.Activities.CSharpValue<ProcessingStatus>(text);
    }

    [Fact]
    public void NamesFollowTheRedactionPolicyAndLoseANewCredential()
    {
        var policy = """{"id":"names","patterns":["customer-\\d+"]}""";
        Run(new Sequence
        {
            Activities =
            {
                Work("Invoice customer-4711"), new Step { DisplayName = "Use synthetic-credential", Text = "argument-canary" },
                new Learn(), new Fail(new InvalidOperationException()) { DisplayName = "never reached", Skip = true }
            }
        }, settings: new() { [SuperExtensionsSettingKeys.RedactionPolicy] = policy });
        var record = Assert.Single(_sink.Records);
        Check(record);
        Assert.Contains("Invoice", record);
        Assert.DoesNotContain("customer-4711", record);
        Assert.DoesNotContain("synthetic-credential", record);
        Assert.DoesNotContain("argument-canary", record);
    }

    // A message or a name that was whole loses only the value itself.
    [Theory]
    [InlineData("mask", "[redacted:secret]")]
    [InlineData("drop", null)]
    public void ASecretThatAStepReadsLaterLeavesTheRestOfTheReport(string mode, string? marker)
    {
        Run(new Sequence
        {
            Activities =
            {
                Recover(new Fail(new InvalidOperationException("Refused vault-canary-value")) { DisplayName = "Use vault-canary-value" }),
                Recover(new Fail(new TimeoutException("Slow answer")) { DisplayName = "Call" }),
                Recover(new Fail(new ArgumentException(new string('a', ValueRedaction.DefaultMaxLength - 5) + "vault-canary-value")) { DisplayName = "Long" }), new ReadSecret()
            }
        }, new(true, Messages: true), new() { [SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"id":"late","mode":"{{mode}}"}""" });
        Assert.DoesNotContain("vault", Assert.Single(_sink.Records));
        var groups = Summary().GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray().ToDictionary(group => Name(group)!);
        Assert.Equal(marker == null ? "[redacted]" : "Refused " + marker, groups[marker == null ? "[redacted]" : "Use " + marker].GetProperty("message"u8).GetString());
        Assert.Equal("Slow answer", groups["Call"].GetProperty("message"u8).GetString());
        Assert.Null(groups["Long"].GetProperty("message"u8).GetString());
    }

    private sealed class ReadSecret : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            ((RunConfiguration)SuperExtensions.SettingsForRun(context)).Secrets.Add("vault-canary-value");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMessageThatWasCutBeforeTheCredentialWasKnownIsLeftOut(bool learn)
    {
        // Longer than any message in the record, so that only its beginning would remain.
        var credential = "late-canary" + new string('x', 4000);
        Run(new TryCatch
        {
            Try = new Fail(new InvalidOperationException("Failed " + credential)) { DisplayName = "Call" },
            Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = learn ? new Learn(credential) : Work("Handler") } } }
        }, new(true, Messages: true));
        var group = Assert.Single(Summary().GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray());
        Assert.Equal(("Call", 1), (Name(group), Number(group, "handled")));
        if (learn) Assert.DoesNotContain("late-canary", Assert.Single(_sink.Records));
        else Assert.StartsWith("Failed late-canary", group.GetProperty("message"u8).GetString());
    }

    [Fact]
    public void ACredentialThatIsLongerThanAMessageIsNotCut()
    {
        // The limit would leave a beginning that no later check recognizes.
        var credential = "early-canary" + new string('x', 4000);
        Run(new Sequence { Activities = { new Learn(credential), Recover(new Fail(new InvalidOperationException("Failed " + credential))) } },
            new(true, Messages: true));
        Assert.DoesNotContain("early-canary", Assert.Single(_sink.Records));
        var group = Assert.Single(Summary().GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray());
        Assert.Equal("Configuration details withheld.", group.GetProperty("message"u8).GetString());
    }

    [Fact]
    public void AHostInstanceUsesTheSettingsOfEachRun()
    {
        var shared = new RunSummaryExtension();
        foreach (var (settings, slowest, message) in new (Dictionary<string, object> Settings, int? Slowest, string? Message)[]
        {
            (new() { ["Super.Diagnostics.RunSummary.Enabled"] = "false" }, null, null),
            (new() { ["Super.Diagnostics.RunSummary.MaxSlowest"] = "1", ["Super.Diagnostics.RunSummary.IncludeMessages"] = "true" }, 1, "Slow answer"),
            (new(), 4, null)
        })
        {
            var root = new Sequence { Activities = { Work("One"), Work("Two"), Recover(new Fail(new TimeoutException("Slow answer"))) } };
            new WorkflowInvoker(root).UseSuperExtensions(root, [shared, _sink], projectSettings: new DictionarySettingsReader(settings)).Invoke(Limit);
            if (slowest == null)
            {
                Assert.Empty(_sink.Records);
                continue;
            }
            var summary = Summary();
            Assert.Equal(slowest, summary.GetProperty("slowest"u8).GetArrayLength());
            var group = Assert.Single(summary.GetProperty("exceptions"u8).GetProperty("groups"u8).EnumerateArray());
            Assert.Equal(message, group.GetProperty("message"u8).GetString());
            _sink.Records.Clear();
        }
    }

    [Theory]
    [InlineData("false", "true", false)]
    [InlineData("false", "true", true)]
    [InlineData("true", "false", true)]
    public void SuperInitializeCanChangeTheSettingsOfAHostInstance(string host, string job, bool faults)
    {
        const string Enabled = "Super.Diagnostics.RunSummary.Enabled";
        var configuration = new Dictionary<string, string> { [Enabled] = job, ["Super.Diagnostics.RunSummary.MaxSlowest"] = "2" };
        var root = new Sequence
        {
            Activities =
            {
                Work("Before"), new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => configuration) },
                Work("One"), Work("Two"), Work("Three"), Recover(new Fail(new IOException()))
            }
        };
        // The workflow collects exceptions from its start or not at all.
        IActivityExtension other = faults ? new FaultListener() : new EndStatus();
        new WorkflowInvoker(root).UseSuperExtensions(root, [other, new RunSummaryExtension(), _sink],
            projectSettings: new DictionarySettingsReader(new() { [Enabled] = host })).Invoke(Limit);
        if (job == "false")
        {
            Assert.Empty(_sink.Records);
            return;
        }
        var summary = Summary();
        Assert.Equal(2, summary.GetProperty("slowest"u8).GetArrayLength());
        var exceptions = summary.GetProperty("exceptions"u8);
        Assert.Equal((faults ? 1 : 0, faults), (Number(exceptions, "handled"), exceptions.GetProperty("observed"u8).GetBoolean()));
        Assert.True(summary.GetProperty("gaps"u8).GetBoolean());
    }

    [Theory]
    [InlineData("false", "true", false)]
    [InlineData("false", "true", true)]
    [InlineData("true", "false", true)]
    public void LoadedSettingsCountWithoutSuperInitialize(string host, string loaded, bool faults)
    {
        const string Enabled = "Super.Diagnostics.RunSummary.Enabled";
        var root = new Sequence
        {
            Activities = { Work("Before"), new Load(new() { [Enabled] = loaded }), Work("One"), Recover(new Fail(new IOException())) }
        };
        IActivityExtension other = faults ? new FaultListener() : new EndStatus();
        new WorkflowInvoker(root).UseSuperExtensions(root, [other, new RunSummaryExtension(), _sink],
            projectSettings: new DictionarySettingsReader(new() { [Enabled] = host })).Invoke(Limit);
        if (loaded == "false")
        {
            Assert.Empty(_sink.Records);
            return;
        }
        var summary = Summary();
        var exceptions = summary.GetProperty("exceptions"u8);
        Assert.Equal((faults ? 1 : 0, faults), (Number(exceptions, "handled"), exceptions.GetProperty("observed"u8).GetBoolean()));
        Assert.DoesNotContain("Before", summary.GetProperty("slowest"u8).EnumerateArray().Select(Name));
        Assert.True(summary.GetProperty("gaps"u8).GetBoolean());
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void ASummaryThatWasOffForATimeHasAGap(string loaded)
    {
        const string Enabled = "Super.Diagnostics.RunSummary.Enabled";
        var configuration = new Dictionary<string, string> { [Enabled] = "true" };
        var root = new Sequence
        {
            Activities =
            {
                Work("Before"), new Load(new() { [Enabled] = loaded }), Work("Between"),
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => configuration) }, Work("After")
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(), _sink]).Invoke(Limit);
        var summary = Summary();
        Assert.Equal(loaded == "false", summary.GetProperty("gaps"u8).GetBoolean());
        // New settings hide the names from before them. "Between" and the end of the step that loads are missing.
        var names = summary.GetProperty("slowest"u8).EnumerateArray().Select(static item => Name(item)!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["After", "Super Initialize", .. Enumerable.Repeat("[redacted]", loaded == "false" ? 1 : 3)], names);
    }

    [Theory]
    [InlineData(RunOutcome.Canceled)]
    [InlineData(RunOutcome.Terminated)]
    [InlineData(RunOutcome.Aborted)]
    public async Task AStoppedRunStillSendsItsSummary(RunOutcome outcome)
    {
        var root = new Sequence { Activities = { Work("Before"), new WaitForSignal { DisplayName = "Wait" } } };
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [new RunSummaryExtension(new(true)), _sink]);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Run(Limit);
        await idle.Task.WaitAsync(Limit);
        switch (outcome)
        {
            case RunOutcome.Canceled: app.Cancel(Limit); break;
            case RunOutcome.Terminated: app.Terminate("Stop", Limit); break;
            default: app.Abort("Stop"); break;
        }
        Assert.True(SpinWait.SpinUntil(() => !_sink.Records.IsEmpty, Limit));
        var summary = Summary();
        Assert.Equal(outcome.ToString(), summary.GetProperty("outcome"u8).GetString());
        Assert.False(summary.GetProperty("partial"u8).GetBoolean());
        Assert.False(summary.GetProperty("suspended"u8).GetBoolean());
    }

    [Fact]
    public void LongListsStayWithinTheLengthThatEverySinkKeeps()
    {
        var root = new Sequence();
        for (int i = 0; i < SummarySettings.MaxSlowest; i++) root.Activities.Add(Work($"{i:00} {new string('é', 200)}"));
        Run(root, new(true, Slowest: SummarySettings.MaxSlowest));
        var record = Assert.Single(_sink.Records);
        Assert.InRange(record.Length, SummaryReport.MaxLength / 2, SummaryReport.MaxLength);
        var summary = Check(record);
        Assert.True(summary.GetProperty("truncated"u8).GetBoolean());
        Assert.All(summary.GetProperty("slowest"u8).EnumerateArray(), item => Assert.Equal(128, Name(item)!.Length));
    }

    [Theory]
    [InlineData(SummaryReport.MaxSinks)]
    [InlineData(64)]
    public void ManySinksStayWithinTheLengthToo(int count)
    {
        // The longest names and counters that can occur, with text that needs six characters for each of its own.
        var sinks = Enumerable.Range(1, count).Select(i =>
            new SuperSinkStatus($"S{i:00}{new string('n', 61)}", 4_000_000_000_000_000, 1_000_000_000_000_000, 1_000_000_000_000_000 + i, i)).ToArray();
        var report = new SummaryReport
        {
            Available = true, ProcessName = new string('<', 200), Status = new() { Sinks = sinks },
            Slowest = Enumerable.Range(1, SummarySettings.MaxSlowest).Select(i =>
                new SlowActivity(new string('<', 200), "Type", $"{i}", "Closed", DateTime.UtcNow, TimeSpan.FromSeconds(1))).ToArray()
        };
        string json = report.ToJson();
        Assert.InRange(json.Length, 1, SummaryReport.MaxLength);
        var summary = Check(json);
        Assert.True(summary.GetProperty("truncated"u8).GetBoolean());
        var health = summary.GetProperty("health"u8);
        var listed = health.GetProperty("sinks"u8).EnumerateArray().ToArray();
        var others = health.GetProperty("otherSinks"u8);
        Assert.Equal((SummaryReport.MaxSinks, count - SummaryReport.MaxSinks), (listed.Length, Number(others, "count")));
        // The last ones lost the most.
        Assert.Equal(sinks.TakeLast(SummaryReport.MaxSinks).Select(sink => sink.Name), listed.Select(item => item.GetProperty("name"u8).GetString()));
        foreach (var (name, total) in new[]
        {
            ("accepted", sinks.Sum(sink => sink.Accepted)), ("exported", sinks.Sum(sink => sink.Exported)), ("dropped", sinks.Sum(sink => sink.Dropped)),
            ("failed", sinks.Sum(sink => sink.Failed)), ("pending", sinks.Sum(sink => sink.Pending))
        }) Assert.Equal(total, listed.Append(others).Sum(item => item.GetProperty(name).GetInt64()));
    }

    [Fact]
    public async Task OneRegistrationKeepsTheCountsOfConcurrentRunsApart()
    {
        var shared = new RunSummaryExtension(new(true));
        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() =>
        {
            var root = Repeat(i, Work("Step"));
            new WorkflowInvoker(root).UseSuperExtensions(root, [shared, _sink]).Invoke(Limit);
        })));
        var closed = _sink.Records.Select(record => Number(Check(record).GetProperty("activities"u8), "closed")).Order().ToArray();
        Assert.Equal(8, closed.Distinct().Count());
        Assert.Single(closed.Zip(closed.Skip(1), (left, right) => right - left).Distinct());
    }

    [Fact]
    public void ALoopAllocatesNothingForEachActivity()
    {
        var probe = new AllocationProbe();
        var root = Repeat(3000, Work("Step"));
        new WorkflowInvoker(root).UseSuperExtensions(root, [probe]).Invoke(Limit);
        Assert.True(probe.Calls > 5000);
        // The runtime can allocate something of its own on this thread, which happened once in CI.
        Assert.InRange(probe.Allocating, 0, 10);
    }

    [Fact]
    public async Task ACodedRunHasTheSameSummary()
    {
        using (var run = CodedRun.Begin("Main", extensions: [new RunSummaryExtension(new(true)), _sink]))
        {
            void Read() => throw new IOException("synthetic");
            try { run.Step("Read file", Read); }
            catch (IOException) { }
            using (run.Scope("Orders"))
                await Task.WhenAll(Enumerable.Range(0, 4).Select(i => run.Step($"Order {i}", () => Task.Delay(5 + 100 * i))));
            run.Complete();
        }
        var summary = Summary();
        var counts = summary.GetProperty("activities"u8);
        Assert.Equal((7, 6, 1), (Number(counts, "executed"), Number(counts, "closed"), Number(counts, "faulted")));
        Assert.Equal(1, Number(summary.GetProperty("exceptions"u8), "handled"));
        var slowest = summary.GetProperty("slowest"u8).EnumerateArray().Select(Name).ToArray();
        // The run and the scope group steps. A step counts even if it runs others. The exception of the first
        // step can take longer than an order on a busy computer.
        Assert.Equal(["Order 3", "Order 2", "Order 1"], slowest.Where(name => name != "Read file").Take(3));
        Assert.DoesNotContain("Main", slowest);
        Assert.DoesNotContain("Orders", slowest);
        Assert.Equal("Closed", summary.GetProperty("outcome"u8).GetString());
    }

    [Fact]
    public async Task EachPartOfASuspendedJobHasItsOwnSummary()
    {
        var seen = new List<Reading>();
        Activity Root() => new Sequence
        {
            Activities = { new SuperInitialize(), Work("Before"), new WaitForSignal(), Read(seen), new WaitForSignal(), Work("After"), Read(seen) }
        };
        var id = await RunInThreeParts(Root, SummaryRobot.Create(typeof(SharedReceiver)));

        var parts = SharedReceiver.For(id).Select(Check).ToArray();
        Assert.Equal([1, 2, 3], parts.Select(item => Number(item, "segment")));
        Assert.Equal([true, true, false], parts.Select(item => item.GetProperty("suspended"u8).GetBoolean()));
        Assert.Equal([null, null, "Closed"], parts.Select(item => item.GetProperty("outcome"u8).GetString()));
        Assert.All(parts, item => Assert.False(item.GetProperty("partial"u8).GetBoolean() || item.GetProperty("gaps"u8).GetBoolean()));
        Assert.Contains("Before", parts[0].GetProperty("slowest"u8).EnumerateArray().Select(Name));
        Assert.DoesNotContain("Before", parts[2].GetProperty("slowest"u8).EnumerateArray().Select(Name));
        Assert.Contains("After", parts[2].GetProperty("slowest"u8).EnumerateArray().Select(Name));
        Assert.Equal([2, 3], seen.Select(item => Number(Check(item.Json), "segment")));
    }

    // Two WaitForSignal activities split the workflow. Each part is a new host, as on another Robot.
    private static async Task<Guid> RunInThreeParts(Func<Activity> root, SummaryRobot robot)
    {
        var store = new MemoryInstanceStore();
        Guid id = default;
        for (int part = 1; part <= 3; part++)
        {
            var app = new WorkflowApplication(root()) { InstanceStore = store };
            app.Extensions.Add(robot.Runtime);
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Idle = _ => idle.TrySetResult();
            app.Unloaded = _ => unloaded.TrySetResult();
            app.Aborted = e => { idle.TrySetException(e.Reason); unloaded.TrySetException(e.Reason); };
            if (part == 1)
            {
                id = app.Id;
                app.Run(Limit);
            }
            else
            {
                app.Load(id, Limit);
                app.ResumeBookmark(WaitForSignal.BookmarkName, null, Limit);
            }
            if (part < 3)
            {
                await idle.Task.WaitAsync(Limit);
                app.Unload(Limit);
            }
            await unloaded.Task.WaitAsync(Limit);
        }
        return id;
    }

    [Fact]
    public async Task ATestRecordingOfAResumedPartIsNotComplete()
    {
        var recordings = new List<string>();
        Activity Read()
        {
            var json = new Variable<string>();
            return new Sequence
            {
                Variables = { json },
                Activities =
                {
                    new GetFlightRecorder { Json = json },
                    new AddToCollection<string> { Collection = new InArgument<ICollection<string>>(_ => recordings), Item = json }
                }
            };
        }
        var robot = SummaryRobot.Create(typeof(FlightRecorderExtension), typeof(SharedReceiver));
        robot.Settings[SuperExtensionsSettingKeys.TestProfile] = true;
        var id = await RunInThreeParts(() => new Sequence
        {
            Activities = { new SuperInitialize(), Work("Before"), Read(), new WaitForSignal(), Read(), new WaitForSignal(), Work("After"), Read() }
        }, robot);

        var parts = recordings.Select(text => JsonDocument.Parse(text).RootElement).ToArray();
        // Nothing is lost in a later part. Even so it cannot say what ran before it, and the summary counts its own part too.
        Assert.Equal([true, false, false], parts.Select(part => part.GetProperty("complete"u8).GetBoolean()));
        Assert.All(parts, part => Assert.Equal(0, Number(part, "dropped")));
        Assert.DoesNotContain("Before", parts[2].GetProperty("transitions"u8).EnumerateArray().Select(Name));
        Assert.Equal([1, 2, 3], SharedReceiver.For(id).Select(record => Number(Check(record), "segment")));
    }

    [Fact]
    public void TheSchemaRejectsOtherShapes()
    {
        Run(Work("Step"));
        var record = Assert.Single(_sink.Records);
        foreach (var broken in new[]
        {
            record.Replace("\"segment\":1", "\"segment\":0"), record.Replace("\"faulted\":0", "\"faulted\":-1"),
            record.Replace("\"outcome\":\"Closed\"", "\"outcome\":\"Done\""), record.Replace("\"suspended\":false,", "")
        })
        {
            Assert.NotEqual(record, broken);
            Assert.NotEmpty(JsonSchemaValidator.Validate(broken, Schema));
        }
    }

    // One loop, two parallel delays, a handled fault, and a branch that loses against a faster one.
    private static Sequence Job() => new()
    {
        DisplayName = "Main",
        Activities =
        {
            Repeat(3, new Sequence { Activities = { Work("Step") } }),
            new Parallel
            {
                Branches =
                {
                    new Delay { DisplayName = "Slow", Duration = TimeSpan.FromMilliseconds(300) },
                    new Delay { DisplayName = "Middle", Duration = TimeSpan.FromMilliseconds(150) }
                }
            },
            Recover(new Fail(new InvalidOperationException("synthetic")) { DisplayName = "Broken" }),
            new Pick
            {
                Branches =
                {
                    new PickBranch { Trigger = new Delay { DisplayName = "Lost", Duration = TimeSpan.FromMinutes(1) } },
                    new PickBranch { Trigger = new Delay { DisplayName = "Won", Duration = TimeSpan.FromMilliseconds(5) } }
                }
            }
        }
    };

    private static Activity Loop(int times) => new Sequence { Activities = { Repeat(times, new Sequence { Activities = { Work("Step") } }) } };

    private static Activity Repeat(int times, Activity body) => new ForEach<int>
    {
        Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, times)), Body = new ActivityAction<int> { Handler = body }
    };

    private static Activity Recover(Activity step) => new TryCatch
    {
        Try = step, Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = Work("Handler") } } }
    };

    private static Activity Work(string name) => new Step { DisplayName = name };

    private static Activity Read(List<Reading> seen)
    {
        var json = new Variable<string>();
        var table = new Variable<DataTable>();
        var partial = new Variable<bool>();
        var available = new Variable<bool>();
        return new Sequence
        {
            Variables = { json, table, partial, available },
            Activities =
            {
                new GetRunSummary { Json = json, Table = table, Partial = partial, Available = available },
                new AddToCollection<Reading>
                {
                    Collection = new InArgument<ICollection<Reading>>(_ => seen),
                    Item = new InArgument<Reading>(c => new Reading(json.Get(c), table.Get(c), partial.Get(c), available.Get(c)))
                }
            }
        };
    }

    [Fact]
    public void TheSummaryNamesThePolicyOfTheOperator()
    {
        Run(Job());
        Assert.False(Summary().TryGetProperty("policy"u8, out _));
        _sink.Records.Clear();
        using var policy = new PolicyFixture();
        policy.Publish(new { }, version: 6);
        policy.UseMachine();
        Run(Job(), settings: new());
        var named = Summary().GetProperty("policy"u8);
        Assert.Equal(("central", 6, 64), (named.GetProperty("id"u8).GetString(), Number(named, "version"), named.GetProperty("sha256"u8).GetString()!.Length));
    }

    // The policy keeps the summary on, but another setting of the project can still turn it off.
    [Theory]
    [InlineData("5", true)]
    [InlineData("none", false)]
    public void AnInvalidSettingThatTurnsOffTheSummaryIsAGap(string slowest, bool active)
    {
        using var policy = new PolicyFixture();
        policy.Publish(new Dictionary<string, object> { ["Super.Diagnostics.RunSummary.Enabled"] = true });
        policy.UseMachine();
        var run = new RunConfiguration(new DictionarySettingsReader(new() { ["Super.Diagnostics.RunSummary.MaxSlowest"] = slowest }));
        using var scope = new RuntimeScope(null, run);
        Assert.Equal(active, ((IRunSummarySource)new RunSummaryExtension()).Summarizes);
        Assert.Equal([typeof(RunSummaryExtension).FullName], run.Central.Required);
    }

    private void Run(Activity root, SummarySettings? summary = null, Dictionary<string, object>? settings = null, RawRecords? raw = null)
    {
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [new RunSummaryExtension(summary ?? new(true)), _sink],
            projectSettings: settings == null ? null : new DictionarySettingsReader(settings));
        if (raw != null) job.Extensions.Add(raw);
        job.Invoke(Limit);
    }

    private JsonElement Summary() => Check(Assert.Single(_sink.Records));

    private static JsonElement Check(string json)
    {
        Assert.Empty(JsonSchemaValidator.Validate(json, Schema));
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static int Number(JsonElement owner, string name) => owner.GetProperty(name).GetInt32();
    private static string? Name(JsonElement owner) => owner.GetProperty("displayName"u8).GetString();
    private static DataRow Row(DataTable table, string section, string name) =>
        Assert.Single(table.Rows.Cast<DataRow>(), row => row["Section"] is string s && s == section && row["Name"] is string n && n == name);

    private sealed record Reading(string Json, DataTable Table, bool Partial, bool Available);

    private sealed class Step : CodeActivity
    {
        public InArgument<string> Text { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    // Many ordinary steps return a value and so derive from the same class as an expression.
    private sealed class TypedStep : CodeActivity<string>
    {
        protected override string Execute(CodeActivityContext context) => "result";
    }

    private sealed class Fail(Exception failure) : CodeActivity
    {
        internal bool Skip { get; init; }
        protected override void Execute(CodeActivityContext context)
        {
            if (!Skip) throw failure;
        }
    }

    // A credential that the run resolves only now.
    private sealed class Learn(string credential = "synthetic-credential") : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            ((RunConfiguration)SuperExtensions.SettingsForRun(context)).Protect(credential);
    }

    /// <summary>Installs settings as Load Configuration does.</summary>
    private sealed class Load(Dictionary<string, string> values) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            var original = (RunConfiguration)SuperExtensions.SettingsForRun(context);
            SuperExtensions.InstallConfiguration(context, original,
                new(original.Project, original.Runtime, values, state: SuperExtensions.StateFor(context)));
        }
    }

    private sealed class RawRecords : TrackingParticipant
    {
        private readonly List<string> _states = [];
        internal Dictionary<string, (DateTime Start, DateTime End)> Times { get; } = [];

        internal RawRecords() => TrackingProfile = new TrackingProfile
        {
            ImplementationVisibility = ImplementationVisibility.All, Queries = { new ActivityStateQuery { States = { "*" } } }
        };

        internal int Count(string state) => _states.Count(item => item == state);

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is not ActivityStateRecord state) return;
            _states.Add(state.State);
            Times.TryGetValue(state.Activity.InstanceId, out var time);
            Times[state.Activity.InstanceId] = state.State == ActivityStates.Executing ? (state.EventTime, default) : (time.Start, state.EventTime);
        }
    }

    // Reads the counters after the run has released everything. It can also send events when the run ends.
    private sealed class EndStatus(Action<ExtensionDispatchTrackingParticipant>? send = null,
        Action<ExtensionDispatchTrackingParticipant>? finish = null) : IWorkflowEventExtension, IBindingCleanup
    {
        private ExtensionDispatchTrackingParticipant? _owner;
        internal SuperStatus Status => _owner!.Configuration!.Health.Snapshot(_owner.Configuration);
        internal SuperStatus? AtCompletion { get; private set; }
        public string Name => "End";
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public bool AppliesTo(Activity activity) => false;
        public void OnRunCompleted(RunCompletedEvent context)
        {
            _owner = RuntimeScope.Dispatcher;
            AtCompletion = SuperExtensions.CurrentStatus;
            send?.Invoke(_owner!);
        }
        void IBindingCleanup.Finish(RunContext binding) => finish?.Invoke(_owner!);
        void IBindingCleanup.Release(RunContext binding) { }
    }

    private sealed class FaultListener : IWorkflowEventExtension
    {
        public string Name => "Faults";
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        public bool AppliesTo(Activity activity) => false;
    }

    // Drives the counts of the summary with the callbacks of a real run and measures only them.
    private sealed class AllocationProbe : IActivityExtension
    {
        private readonly RunSummaryExtension _inner = new(new SummarySettings(true));
        internal int Allocating { get; private set; }
        internal int Calls { get; private set; }
        public string Name => "Probe";
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => Measure(context, start: true);
        public void OnActivityClosed(ExtensionExecutionContext context) => Measure(context, start: false);

        private void Measure(ExtensionExecutionContext context, bool start)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            if (start) _inner.OnActivityStarted(context);
            else _inner.OnActivityClosed(context);
            // The first iterations look at each definition once.
            if (++Calls > 100 && GC.GetAllocatedBytesForCurrentThread() != before) Allocating++;
        }
    }
}
