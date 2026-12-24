using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;
using Parallel = System.Activities.Statements.Parallel;

[assembly: Super.Extensions.SuperExtension(typeof(SpanTreeTests.DiscoveredSpans))]

namespace Super.Extensions.Tests;

public sealed class SpanTreeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private const string Volume = SuperExtensionsSettingKeys.VolumePolicy;
    private const string Rules = SuperExtensionsSettingKeys.ActivityRules;
    private const string Everything = """{"successPercent":100,"exclude":[]}""";
    private const string EverythingAtTheEnd = """{"slowest":4096,"exclude":[],"slowRunMs":0}""";

    [Theory]
    [InlineData(Everything)]
    [InlineData(EverythingAtTheEnd)]
    public void EachSpanBelongsToTheInstanceThatScheduledIt(string volume)
    {
        // Both branches repeat the same definitions at the same time.
        var root = new Sequence
        {
            DisplayName = "Main",
            Activities = { new Parallel { Branches = { Loop("Left"), Loop("Right") } }, Work("Last") }
        };
        var raw = new RawRecords();
        var spans = Run(root, new() { [Volume] = volume }, raw).Spans;

        var job = AssertOneTree(spans);
        Assert.Equal("Main", job.Name);
        Assert.Equal(raw.Ended.Count + 1, spans.Count);
        var byInstance = spans.Where(span => !span.IsJob).ToDictionary(span => (string)Value(span, Names.ActivityInstanceId)!);
        foreach (var (instance, record) in raw.Ended)
        {
            var span = byInstance[instance];
            Assert.Equal(raw.Parents[instance] is { } parent ? byInstance[parent].SpanId : job.SpanId, span.ParentSpanId);
            Assert.Equal(record.Activity.Name, span.Name);
            Assert.Equal(record.Activity.Id, Value(span, Names.ActivityId));
            Assert.Equal(record.Activity.TypeName, Value(span, Names.ActivityClrType));
            Assert.Equal(ActivityStates.Closed, Value(span, Names.ActivityState));
            Assert.Equal(record.EventTime, span.End);
            Assert.True(span.Start <= raw.Started[instance].EventTime);
        }
        Assert.Equal(6, spans.Count(span => span.Name == "Body"));
        Assert.Equal("ForEach", Value(spans.First(span => span.Name == "Left"), Names.ActivityType));
        Assert.Equal(raw.Outcome!.EventTime, job.End);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"slowest":1,"slowRunMs":0}""")]
    [InlineData("""{"successPercent":100}""")]
    [InlineData("""{"successPercent":100,"exclude":[],"perJob":3}""")]
    [InlineData("""{"successPercent":100,"exclude":[],"perMinute":2}""")]
    [InlineData("""{"exclude":[],"flushIntervalMs":1}""")]
    [InlineData("""{"exclude":[],"bufferEvents":2}""")]
    [InlineData("""{"exclude":[],"bufferBytes":2000,"fallbackPercent":100}""")]
    [InlineData("""{"successPercent":100,"exclude":[],"maxDepth":1}""")]
    [InlineData("""{"successPercent":100,"exclude":[],"minDurationMs":2}""")]
    [InlineData("""{"exclude":["*"]}""")]
    [InlineData("""{"defaultLevel":"Errors"}""")]
    [InlineData("not json")]
    public void SelectionNeverNamesAMissingParent(string volume)
    {
        var root = new Sequence
        {
            Activities =
            {
                new Parallel { Branches = { Loop("Left"), Loop("Right") } }, Handle<Exception>(new Fail()),
                new Parallel { CompletionCondition = true, Branches = { Work("Winner"), Work("Unreached") } },
                Handle<Exception>(WithBrokenText("Write")), Handle<Exception>(new Both { First = Sum(), Second = Broken() }),
                Work("Last")
            }
        };
        AssertOneTree(Run(root, new() { [Volume] = volume }).Spans);
    }

    [Theory]
    [InlineData("{}", "Invoice")]
    [InlineData(Everything, "Invoice")]
    // The step has left before the policy learns that it needs the sequence.
    [InlineData("""{"successPercent":100}""", "Main")]
    public void AStepIsInsideASequenceThatFailsLaterUnlessItLeftBefore(string volume, string expected)
    {
        var root = Workflow(new Sequence { DisplayName = "Invoice", Activities = { Work("Check"), new Fail() } });
        var recorder = Observe(root, new() { [Volume] = volume }, out var invoker);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));

        AssertOneTree(recorder.Spans);
        Assert.Contains("Check", ChildrenOf(recorder.Spans, expected));
        Assert.Contains("Fail", ChildrenOf(recorder.Spans, "Invoice"));
        Assert.Contains("Invoice", ChildrenOf(recorder.Spans, "Main"));
    }

    [Fact]
    public void AHiddenActivityGivesItsChildrenToTheNextAncestorWithoutItsName()
    {
        var root = new Sequence
        {
            DisplayName = "Main",
            Activities =
            {
                new Sequence
                {
                    DisplayName = "Payroll of Ada",
                    Activities = { Work("Lookup"), new Sequence { DisplayName = "Steps", Activities = { Work("Pay") } } }
                }
            }
        };
        var spans = Run(root, new()
        {
            [Volume] = Everything,
            [Rules] = """[{"displayName":"Payroll*","level":"Off"}]"""
        }).Spans;

        AssertOneTree(spans);
        Assert.Equal(["Lookup", "Steps"], ChildrenOf(spans, "Main"));
        Assert.Equal(["Pay"], ChildrenOf(spans, "Steps").Where(name => name == "Pay"));
        Assert.DoesNotContain("Ada", string.Join(' ', spans.SelectMany(Text)));
    }

    [Fact]
    public void ArgumentExpressionsAreInsideTheActivityThatOwnsThem()
    {
        var total = new Variable<int>("total");
        var root = new Sequence
        {
            DisplayName = "Main",
            Variables = { total },
            Activities =
            {
                new Assign<int>
                {
                    DisplayName = "Add up",
                    To = total,
                    Value = new Add<int, int, int> { DisplayName = "Expression", Left = 1, Right = 2 }
                }
            }
        };
        var raw = new RawRecords();
        var spans = Run(root, new() { [Volume] = Everything }, raw).Spans;

        AssertOneTree(spans);
        var owner = spans.Single(span => span.Name == "Add up");
        var expression = spans.Single(span => span.Name == "Expression");
        Assert.Equal(owner.SpanId, expression.ParentSpanId);
        // The runtime evaluates arguments first. The owner's own record comes after the expression has closed.
        Assert.True(raw.Started[Instance(owner)].RecordNumber > raw.Ended[Instance(expression)].RecordNumber);
        Assert.Equal(expression.Start, owner.Start);
    }

    [Theory]
    [InlineData(Everything)]
    [InlineData(EverythingAtTheEnd)]
    public void AHandledFaultFailsOnlyItsSource(string volume)
    {
        var root = Workflow(Handle<InvalidOperationException>(new Sequence { DisplayName = "Inner", Activities = { new Fail() } },
            Work("Recover")), Work("Next"));
        var spans = Run(root, new() { [Volume] = volume }).Spans;

        var job = AssertOneTree(spans);
        Assert.False(job.Failed);
        Assert.Null(Value(job, Names.ErrorType));
        Assert.Equal("Closed", Value(job, Names.RunOutcome));
        var source = Assert.Single(spans, span => span.Failed);
        Assert.Equal("Fail", source.Name);
        Assert.Equal(typeof(InvalidOperationException).FullName, Value(source, Names.ErrorType));
        Assert.Equal(true, Value(source, Names.FaultHandled));
        Assert.Equal("System", Value(source, Names.FaultKind));
        Assert.Equal(new(typeof(InvalidOperationException).FullName!, FaultKind.System, source.Fault!.Time, true, "Bad input"),
            source.Fault);
        Assert.InRange(source.Fault.Time, source.Start, job.End);
        Assert.Equal("Canceled", Value(spans.Single(span => span.Name == "Inner"), Names.ActivityState));
        Assert.All(spans, span => Assert.True(span.Fault == null || span == source));
        Assert.Contains(spans, span => span.Name == "Recover");
        Assert.Contains(spans, span => span.Name == "Next");
    }

    [Theory]
    [InlineData(Everything)]
    [InlineData(EverythingAtTheEnd)]
    public void AnUnhandledFaultFailsItsAncestorsAndTheJob(string volume)
    {
        var root = Workflow(Work("First"), new Sequence { DisplayName = "Inner", Activities = { new Fail() } });
        var recorder = Observe(root, new() { [Volume] = volume }, out var invoker);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));

        var spans = recorder.Spans;
        var job = AssertOneTree(spans);
        string type = typeof(InvalidOperationException).FullName!;
        Assert.Equal(["Fail", "Inner", "Main", job.Name], spans.Where(span => span.Failed).Select(span => span.Name));
        Assert.All(spans.Where(span => span.Failed), span => Assert.Equal(type, Value(span, Names.ErrorType)));
        Assert.Equal("Faulted", Value(job, Names.RunOutcome));
        // One exception, reported where it started.
        var source = Assert.Single(spans, span => span.Fault != null);
        Assert.Equal("Fail", source.Name);
        Assert.Equal(false, Value(source, Names.FaultHandled));
        Assert.Equal(false, source.Fault!.Handled);
    }

    // The runtime schedules every branch first. It also reports an end for those that it never starts.
    [Theory]
    [InlineData("condition", Everything)]
    [InlineData("condition", EverythingAtTheEnd)]
    [InlineData("fault", Everything)]
    [InlineData("fault", EverythingAtTheEnd)]
    [InlineData("terminate", Everything)]
    [InlineData("terminate", EverythingAtTheEnd)]
    public void ABranchThatNeverRanHasNoSpan(string how, string volume)
    {
        var race = new Parallel { DisplayName = "Race", Branches = { Work("First"), Work("Second"), Work("Third") } };
        if (how == "condition") race.CompletionCondition = true;
        else race.Branches[1] = how == "fault" ? new Fail() : new TerminateWorkflow { Reason = "Stop" };
        var raw = new RawRecords();
        var recorder = Observe(Workflow(race), new() { [Volume] = volume }, out var invoker);
        invoker.Extensions.Add(raw);
        Assert.Equal(how == "condition", Record.Exception(() => invoker.Invoke(Timeout)) == null);

        AssertOneTree(recorder.Spans);
        Assert.Contains(raw.Ended.Values, record => record.Activity.Name == "Third" && !raw.Started.ContainsKey(record.Activity.InstanceId));
        Assert.Equal(raw.Started.Keys.Order(), recorder.Spans.Where(span => !span.IsJob).Select(Instance).Order());
        Assert.All(recorder.Spans, span => Assert.Null(Value(span, Names.ActivityStarted)));
    }

    [Fact]
    public void ABranchThatNeverRanUsesNoneOfTheVolumeLimits()
    {
        var root = Workflow(new Parallel
        {
            DisplayName = "Race",
            CompletionCondition = true,
            Branches = { Work("First"), Work("Second"), Work("Third") }
        }, Work("Next"));
        var spans = Run(root, new() { [Volume] = """{"successPercent":100,"exclude":[],"perJob":4}""" }).Spans;
        AssertOneTree(spans);
        // The limit has room for the first branch, the condition, the Parallel and the last step.
        Assert.Equal(["Next", "Race"], ChildrenOf(spans, "Main").Order());
    }

    // The runtime faults an activity before it runs if it cannot evaluate an input. That is where the exception started.
    [Theory]
    [InlineData(true, Everything)]
    [InlineData(true, EverythingAtTheEnd)]
    [InlineData(false, Everything)]
    [InlineData(false, EverythingAtTheEnd)]
    public void AnActivityWithABrokenInputIsMarkedAsNotStarted(bool handled, string volume)
    {
        var step = WithBrokenText("Write");
        var recorder = Observe(Workflow(handled ? Handle<FormatException>(step) : step), new() { [Volume] = volume }, out var invoker);
        Assert.Equal(handled, Record.Exception(() => invoker.Invoke(Timeout)) == null);

        var job = AssertOneTree(recorder.Spans);
        Assert.Equal(!handled, job.Failed);
        var source = Assert.Single(recorder.Spans, span => span.Fault != null);
        Assert.Equal("Write", source.Name);
        Assert.Equal((typeof(FormatException).FullName, handled), (source.Fault!.Type, source.Fault.Handled));
        Assert.Equal("Faulted", Value(source, Names.ActivityState));
        Assert.Same(source, Assert.Single(recorder.Spans, span => Value(span, Names.ActivityStarted) != null));
        Assert.Equal(false, Value(source, Names.ActivityStarted));
    }

    [Theory]
    [InlineData(true, Everything)]
    [InlineData(true, EverythingAtTheEnd)]
    [InlineData(false, Everything)]
    [InlineData(false, EverythingAtTheEnd)]
    public void InputsKeepTheirOwnerIfOneOfThemFails(bool handled, string volume)
    {
        var step = new Both { DisplayName = "Both", First = Sum(), Second = Broken() };
        var recorder = Observe(Workflow(handled ? Handle<DivideByZeroException>(step) : step), new() { [Volume] = volume }, out var invoker);
        Assert.Equal(handled, Record.Exception(() => invoker.Invoke(Timeout)) == null);

        AssertOneTree(recorder.Spans);
        string type = typeof(DivideByZeroException).FullName!;
        Assert.Equal(["Broken", "Sum"], ChildrenOf(recorder.Spans, "Both").Order());
        Assert.Equal(type, recorder.Spans.Single(span => span.Name == "Broken").Fault!.Type);
        var owner = Assert.Single(recorder.Spans, span => Value(span, Names.ActivityStarted) != null);
        Assert.Equal("Both", owner.Name);
        Assert.Null(owner.Fault);
        Assert.Equal(handled ? "Canceled" : "Faulted", Value(owner, Names.ActivityState));
        Assert.Equal(handled ? null : type, Value(owner, Names.ErrorType));
    }

    [Theory]
    [InlineData("fault", "Faulted", "System.InvalidOperationException")]
    [InlineData("terminate", "Faulted", SpanTree.OtherError)]
    [InlineData("cancel", "Canceled", null)]
    [InlineData("abort", "Scheduled", null)]
    public async Task AnActivityThatStillWaitsForAnInputIsNotReportedAsRunning(string how, string state, string? error)
    {
        foreach (var volume in new[] { Everything, EverythingAtTheEnd })
        {
            var root = Workflow(new Parallel
            {
                Branches =
                {
                    new Both { DisplayName = "Both", First = Sum(), Second = new WaitForValue { DisplayName = "Waiting" } },
                    new Sequence { Activities = { new WaitForSignal(), new Fail() } }
                }
            });
            var recorder = new SpanRecorder();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var app = new WorkflowApplication(root).UseSuperExtensions(root, [recorder], projectSettings: Settings(volume));
            app.Idle = _ => idle.TrySetResult();
            app.Completed = _ => done.TrySetResult();
            app.Aborted = _ => done.TrySetResult();
            app.Run(Timeout);
            await idle.Task.WaitAsync(Timeout);
            if (how == "fault") app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout);
            else if (how == "terminate") app.Terminate("Stop", Timeout);
            else if (how == "cancel") app.Cancel(Timeout);
            else app.Abort("Stop");
            await done.Task.WaitAsync(Timeout);
            await recorder.Flushed.WaitAsync(Timeout);

            AssertOneTree(recorder.Spans);
            Assert.Equal(["Sum", "Waiting"], ChildrenOf(recorder.Spans, "Both").Order());
            var owner = Assert.Single(recorder.Spans, span => Value(span, Names.ActivityStarted) != null);
            Assert.Equal("Both", owner.Name);
            Assert.Equal(state, Value(owner, Names.ActivityState));
            Assert.Equal(error, Value(owner, Names.ErrorType));
        }
    }

    [Theory]
    [InlineData(Everything)]
    [InlineData(EverythingAtTheEnd)]
    public void WithoutFaultRecordsOnlyAnUnhandledInputFailureIsVisible(string volume)
    {
        var root = Workflow(Handle<FormatException>(WithBrokenText("Handled")), WithBrokenText("Unhandled"));
        var recorder = new QuietRecorder();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], projectSettings: Settings(volume));
        Assert.Throws<FormatException>(() => invoker.Invoke(Timeout));

        AssertOneTree(recorder.Spans);
        // Nothing separates a handled failure from an activity that was never reached.
        Assert.DoesNotContain(recorder.Spans, span => span.Name == "Handled");
        var step = recorder.Spans.Single(span => span.Name == "Unhandled");
        Assert.True(step.Failed);
        Assert.Null(step.Fault);
        Assert.Equal(SpanTree.OtherError, Value(step, Names.ErrorType));
        Assert.Equal(false, Value(step, Names.ActivityStarted));
    }

    [Fact]
    public void RethrowReportsTheOriginalFaultOnce()
    {
        var root = Workflow(Handle<InvalidOperationException>(new Fail(), new Rethrow { DisplayName = "Rethrow" }));
        var recorder = Observe(root, new() { [Volume] = Everything }, out var invoker);
        Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));

        var job = AssertOneTree(recorder.Spans);
        Assert.True(job.Failed);
        Assert.Equal("Fail", Assert.Single(recorder.Spans, span => span.Fault != null).Name);
        var rethrow = recorder.Spans.Single(span => span.Name == "Rethrow");
        Assert.True(rethrow.Failed);
        Assert.Equal(typeof(InvalidOperationException).FullName, Value(rethrow, Names.ErrorType));
    }

    [Fact]
    public void AFaultInACatchKeepsBothSources()
    {
        var root = Workflow(Handle<InvalidOperationException>(new Fail(), new Fail(new ArgumentException("Second")) { DisplayName = "Second" }));
        var recorder = Observe(root, new() { [Volume] = Everything }, out var invoker);
        Assert.Throws<ArgumentException>(() => invoker.Invoke(Timeout));

        var job = AssertOneTree(recorder.Spans);
        Assert.Equal(typeof(ArgumentException).FullName, Value(job, Names.ErrorType));
        var faults = recorder.Spans.Where(span => span.Fault != null).ToDictionary(span => span.Name, span => span.Fault!);
        Assert.Equal(2, faults.Count);
        Assert.Equal(typeof(InvalidOperationException).FullName, faults["Fail"].Type);
        Assert.True(faults["Fail"].Handled);
        Assert.Equal(typeof(ArgumentException).FullName, faults["Second"].Type);
        Assert.False(faults["Second"].Handled);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("give up")]
    [InlineData("keep trying")]
    public void ADecidedFaultLeavesDuringTheRun(string handling)
    {
        const int count = 200;
        // None of the scopes around the failure closes, or not before the last attempt.
        Activity Step(int attempts) => handling == "replace"
            ? Handle<ArgumentException>(Handle<InvalidOperationException>(new Fail(), new Fail(new ArgumentException()) { DisplayName = "Second" }))
            : Handle<InvalidOperationException>(new KeepTrying(new Fail(), attempts, succeeds: false));
        Activity body = handling == "keep trying" ? Step(count) : new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, count / 2)),
            Body = new ActivityAction<int> { Handler = Step(2) }
        };
        int held = 0;
        ExtensionDispatchTrackingParticipant? dispatcher = null;
        var recorder = new SpanRecorder { Received = _ => held = Math.Max(held, dispatcher!.UndecidedFaults) };
        var root = Workflow(body, Work("Next"));
        dispatcher = new(root, false, ExtensionRegistry.ForHost([recorder]), Settings(Everything));
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(Timeout);

        AssertOneTree(recorder.Spans);
        var names = recorder.Spans.Select(span => span.Name).ToList();
        var faults = recorder.Spans.Where(span => span.Fault != null).ToList();
        Assert.Equal(count, faults.Count);
        Assert.All(faults, span => Assert.Equal(true, span.Fault!.Handled));
        Assert.All(names.Skip(names.IndexOf("Next")), name => Assert.DoesNotContain(name, new[] { "Fail", "Second" }));
        // One fault per scope that is still open, whatever the number of attempts.
        Assert.InRange(held, 0, 2);
        Assert.Equal(0, dispatcher.UndecidedFaults);
    }

    [Fact]
    public void ARuleThatHidesTheSourceAlsoHidesItsException()
    {
        var root = Workflow(new Fail(new SecretException()) { DisplayName = "Private step" }, Work("Unreached"));
        var recorder = Observe(root, new()
        {
            [Volume] = Everything,
            [Rules] = """[{"displayName":"Private*","level":"Off"}]"""
        }, out var invoker);
        Assert.Throws<SecretException>(() => invoker.Invoke(Timeout));

        var job = AssertOneTree(recorder.Spans);
        Assert.True(job.Failed);
        Assert.Equal(SpanTree.OtherError, Value(job, Names.ErrorType));
        Assert.DoesNotContain("Secret", string.Join(' ', recorder.Spans.SelectMany(Text)));
        Assert.DoesNotContain("Private", string.Join(' ', recorder.Spans.SelectMany(Text)));
    }

    [Theory]
    [InlineData("terminate activity", "Terminated", true)]
    [InlineData("terminate", "Terminated", true)]
    [InlineData("cancel", "Canceled", false)]
    [InlineData("abort", "Aborted", true)]
    public async Task AStoppedJobExportsWhatRan(string how, string outcome, bool failed)
    {
        Activity last = how == "terminate activity" ? new TerminateWorkflow { Reason = "Stop" } : new WaitForSignal { DisplayName = "Wait" };
        var root = Workflow(Work("First"), new Sequence { DisplayName = "Inner", Activities = { last } });
        var recorder = new SpanRecorder();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [recorder], projectSettings: Settings(Everything));
        app.Idle = _ => idle.TrySetResult();
        app.Completed = _ => done.TrySetResult();
        app.Aborted = _ => done.TrySetResult();
        app.Run(Timeout);
        if (how != "terminate activity")
        {
            await idle.Task.WaitAsync(Timeout);
            if (how == "terminate") app.Terminate("Stop", Timeout);
            else if (how == "cancel") app.Cancel(Timeout);
            else app.Abort("Stop");
        }
        await done.Task.WaitAsync(Timeout);
        await recorder.Flushed.WaitAsync(Timeout);

        var spans = recorder.Spans;
        var job = AssertOneTree(spans);
        Assert.Equal(failed, job.Failed);
        Assert.Equal(outcome, Value(job, Names.RunOutcome));
        Assert.Equal(failed ? outcome : null, Value(job, Names.ErrorType));
        Assert.DoesNotContain(spans, span => span.Fault != null);
        Assert.Equal("Closed", Value(spans.Single(span => span.Name == "First"), Names.ActivityState));
        var inner = spans.Single(span => span.Name == "Inner");
        // An abort leaves no terminal records. Never report how such an activity ended.
        string state = how switch { "abort" => "Executing", "cancel" => "Canceled", _ => "Faulted" };
        Assert.Equal(state, Value(inner, Names.ActivityState));
        Assert.Equal(state == "Faulted", inner.Failed);
        Assert.Equal(state == "Faulted" ? SpanTree.OtherError : null, Value(inner, Names.ErrorType));
        Assert.Equal(1, recorder.Flushes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AJobThatItsHostCancelsAfterAnExceptionHasFailed(bool details)
    {
        var root = Workflow(Work("First"), new Fail());
        var recorder = details ? new SpanRecorder() : new QuietRecorder();
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [recorder], projectSettings: Settings(Everything));
        app.OnUnhandledException = _ => UnhandledExceptionAction.Cancel;
        app.Run(Timeout);
        await recorder.Flushed.WaitAsync(Timeout);

        var job = AssertOneTree(recorder.Spans);
        Assert.Equal("Canceled", Value(job, Names.RunOutcome));
        Assert.True(job.Failed);
        Assert.Equal(details ? typeof(InvalidOperationException).FullName : "Faulted", Value(job, Names.ErrorType));
    }

    [Theory]
    // The first step leaves at once here, so the workflow around it is sent outside the limit.
    [InlineData("""{"successPercent":100,"exclude":[],"perJob":4}""", 42)]
    [InlineData("""{"successPercent":0,"exclude":[],"perJob":4}""", 43)]
    [InlineData("""{"successPercent":0,"exclude":[],"perJob":4,"bufferEvents":1}""", 43)]
    public async Task UnfinishedActivitiesCountTowardsTheVolumeLimits(string volume, int counted)
    {
        var parallel = new Parallel { DisplayName = "Branches" };
        for (int i = 0; i < 20; i++)
            parallel.Branches.Add(new Sequence { DisplayName = "Branch", Activities = { new WaitForValue { DisplayName = "Wait" } } });
        var recorder = new SpanRecorder();
        var root = Workflow(Work("Before"), parallel);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [recorder], projectSettings: Settings(volume));
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Abort("Stop");
        await recorder.Flushed.WaitAsync(Timeout);

        var job = AssertOneTree(recorder.Spans);
        // The limit counts every activity. Only the parents of an exported one can follow outside it.
        Assert.InRange(recorder.Spans.Count, 5, 7);
        Assert.Equal((4, counted - 4), (job.Run.Volume.Selected, job.Run.Volume.Limited));
        // The complete ones come first, even if they fill the buffer.
        Assert.Single(recorder.Spans, span => span.Name == "Before");
    }

    [Fact]
    public async Task AnUnloadedSegmentLeavesACompleteTree()
    {
        var store = new MemoryInstanceStore();
        var root = Workflow(Work("Before"), new Sequence { DisplayName = "Inner", Activities = { new WaitForSignal { DisplayName = "Wait" }, Work("After") } });
        var first = new SpanRecorder();
        var app = Host(root, store, first, out var idle, out var unloaded);
        app.Run(Timeout);
        await idle.WaitAsync(Timeout);
        app.Persist(Timeout);
        // Closed spans leave with the saved state. Open ones wait for the end of this segment.
        Assert.Equal("Before", Assert.Single(first.Spans, span => span.Name == "Before").Name);
        Assert.DoesNotContain(first.Spans, span => span.IsJob || span.Name == "Inner");
        app.Unload(Timeout);
        await unloaded.WaitAsync(Timeout);

        var job = AssertOneTree(first.Spans);
        Assert.False(job.Failed);
        Assert.Null(Value(job, Names.RunOutcome));
        Assert.Equal(["Inner", "Main", "Wait"], first.Spans.Where(span => Equals(Value(span, Names.ActivityState), "Executing"))
            .Select(span => span.Name).Order());
        Assert.All(first.Spans.Where(span => span.Name is "Inner" or "Main" or "Wait"), span => Assert.Equal(job.End, span.End));
        Assert.Equal(1, first.Flushes);

        var second = new SpanRecorder();
        var resumed = Host(root, store, second, out _, out var finished);
        resumed.Load(app.Id, Timeout);
        Assert.Equal(BookmarkResumptionResult.Success, resumed.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));
        await finished.WaitAsync(Timeout);

        // The new host never saw the open activities start. The saved state names their parents.
        job = AssertOneTree(second.Spans);
        Assert.Equal("Closed", Value(job, Names.RunOutcome));
        Assert.Equal(["Main"], ChildrenOf(second.Spans, job));
        Assert.Equal(["Inner"], ChildrenOf(second.Spans, "Main"));
        Assert.Equal(["After", "Wait"], ChildrenOf(second.Spans, "Inner").Order());
        Assert.Empty(first.Spans.Select(span => span.SpanId).Intersect(second.Spans.Select(span => span.SpanId)));
    }

    [Fact]
    public void NewSettingsDropTheNamesOfASavedStateAndAPauseDropsItsActivities()
    {
        var tree = new SpanTree(_ => null, _ => true, _ => ("", null), _ => { });
        tree.Resume(new() { ["5"] = new("1.1", "3", "Approve", SpanKind.Producer) });
        // The activities could have moved on since the first call.
        tree.Resume(new() { ["6"] = new("1.2", "3") });
        Assert.Equal(new() { ["5"] = new("1.1", "3", "Approve", SpanKind.Producer) }, tree.Suspend());
        tree.Reset(paused: false);
        Assert.Equal(new() { ["5"] = new("1.1", "3") }, tree.Suspend());
        tree.Reset(paused: true);
        Assert.Empty(tree.Suspend());
    }

    [Theory]
    [InlineData(WorkflowEvents.Hierarchy | WorkflowEvents.Faults)]
    [InlineData(WorkflowEvents.None)]
    public void ADiscoveredSinkGetsATreeEvenWithoutTheAdditionalEvents(WorkflowEvents events)
    {
        var project = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"), """{"dependencies":{"Super.Extensions.Tests":"1"}}""");
            var executor = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var host = (RecordingExecutorRuntime)executor;
            host.JobInformation = FakeJobInformation.Create(project.FullName);
            host.Settings = new DictionarySettingsReader(new()
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(DiscoveredSpans).FullName!,
                [Volume] = Everything
            });
            DiscoveredSpans.Last = null;
            // The initializer runs after the parents have started, so their records come from the replay buffer.
            var root = Workflow(new Sequence { DisplayName = "Setup", Activities = { new SuperInitialize { AdditionalEvents = events } } },
                Loop("Loop"), Handle<Exception>(new Fail()), new Fail());
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(executor);
            Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));

            var spans = DiscoveredSpans.Last!.Spans;
            var job = AssertOneTree(spans);
            Assert.Equal(["Loop", "Setup"], ChildrenOf(spans, "Main").Where(name => name is "Loop" or "Setup").Order());
            Assert.Equal(["Body", "Body", "Body"], ChildrenOf(spans, "Loop").Where(name => name == "Body"));
            Assert.Equal(["Main"], ChildrenOf(spans, job));
            Assert.Equal("Faulted", Value(job, Names.RunOutcome));
            Assert.True(job.Failed);
            bool details = events != WorkflowEvents.None;
            Assert.Equal(details ? typeof(InvalidOperationException).FullName : "Faulted", Value(job, Names.ErrorType));
            Assert.Equal(details ? 2 : 0, spans.Count(span => span.Fault != null));
            Assert.All(spans.Where(span => span.Name == "Fail"), span =>
                Assert.Equal(details ? typeof(InvalidOperationException).FullName : SpanTree.OtherError, Value(span, Names.ErrorType)));
            Assert.Equal(details ? 0 : 1, host.Messages.Count(message => message.Contains("profile lacks Faults, Hierarchy")));
        }
        finally { project.Delete(recursive: true); }
    }

    [Fact]
    public void PersistingSendsAnUndecidedFaultOnce()
    {
        var sent = new List<SpanRecord>();
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        SpanFault Fault(bool? handled) => new("Error", FaultKind.System, now, handled, null);
        SpanTree.Node Fail(string instance)
        {
            var node = tree.Observe(leaf(instance), now)!;
            tree.Close(node, new(now, ActivityStates.Faulted, instance, null), awaitFault: true);
            tree.FaultRaised(instance, Fault(null));
            return node;
        }

        tree.Keep(Fail("Chosen"));
        var later = Fail("Chosen later");
        tree.Commit(run);
        Assert.Empty(sent);
        // The run can leave this process while a handler still works on the fault.
        tree.Commit(run, force: true);
        Assert.Equal("Chosen", Assert.Single(sent).Name);
        Assert.Null(sent[0].Fault!.Handled);

        tree.FaultDecided("Chosen", handled: true, Fault(true));
        tree.FaultDecided("Chosen later", handled: true, Fault(true));
        tree.Commit(run);
        Assert.Single(sent);
        tree.Keep(later);
        tree.Commit(run);
        Assert.Equal(["Chosen", "Chosen later"], sent.Select(span => span.Name));
        Assert.True(sent[1].Fault!.Handled);
        Assert.Equal(0, tree.UndecidedCount);
    }

    [Fact]
    public void TheLastCommitSendsAnOwnerThatOnlyALateInputNames()
    {
        var sent = new List<SpanRecord>();
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        tree.Schedule(null, leaf("Owner"));
        tree.Schedule(leaf("Owner"), leaf("Input"));
        var input = tree.Observe(leaf("Input"), now)!;
        tree.Close(input, new(now, ActivityStates.Closed, "Input", null), awaitFault: false);
        var owner = tree.Observe(leaf("Owner"), now)!;
        owner.Skipped = true;
        tree.Close(owner, new(now, ActivityStates.Faulted, "Owner", null, NeverRan: true), awaitFault: true);

        tree.Keep(input);
        tree.Commit(run, force: true);
        Assert.Equal(["Input", "Owner"], sent.Select(span => span.Name));
        Assert.Equal(sent[1].SpanId, sent[0].ParentSpanId);
        Assert.Equal(0, tree.UndecidedCount);
    }

    [Fact]
    public void FailedInputsOfAnOpenScopeAreBounded()
    {
        var sent = new List<SpanRecord>();
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        tree.Schedule(null, leaf("Scope"));
        SpanTree.Node Fail(string instance)
        {
            tree.Schedule(leaf("Scope"), leaf(instance));
            var node = tree.Observe(leaf(instance), now)!;
            node.Skipped = true;
            tree.Close(node, new(now, ActivityStates.Faulted, instance, null, NeverRan: true), awaitFault: true);
            Assert.InRange(tree.UndecidedCount, 0, SpanTree.MaxOpen);
            return node;
        }

        // A scope that decides each fault keeps none of its attempts.
        var scope = Fail("Decided").Parent!;
        tree.FaultRaised("Decided", new("Error", FaultKind.System, now, null, null));
        tree.FaultDecided("Decided", handled: true, new("Error", FaultKind.System, now, true, null));
        Assert.Empty(scope.Waiting!);

        // Without fault records nothing decides them.
        for (int i = 0; i < SpanTree.MaxOpen + 100; i++) Fail(i.ToString());
        Assert.Equal(tree.UndecidedCount, scope.Waiting!.Count);
        var last = Fail("Last");
        tree.FaultRaised("Last", null);
        Assert.Equal(1, tree.UndecidedCount);
        tree.Keep(last);
        tree.Commit(run, force: true);
        Assert.Equal("Last", Assert.Single(sent).Name);
        Assert.Equal(0, tree.UndecidedCount);
        Assert.Empty(scope.Waiting!);
    }

    [Fact]
    public void OpenSpansAreBoundedAndWarnOnce()
    {
        var sent = new List<SpanRecord>();
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        int extra = 100;
        for (int i = 0; i < SpanTree.MaxOpen + extra; i++) tree.Observe(leaf(i.ToString()), now);
        Assert.Equal(SpanTree.MaxOpen, tree.OpenCount);

        for (int i = 0; i < SpanTree.MaxOpen + extra; i++)
        {
            var node = tree.Observe(leaf(i.ToString()), now);
            // Closed activities free their slots, so later completions are tracked again.
            Assert.NotNull(node);
            tree.Keep(node);
            tree.Close(node, new(now, ActivityStates.Closed, "Leaf", null), awaitFault: false);
        }
        tree.Commit(run);
        Assert.Equal(0, tree.OpenCount);
        Assert.Equal(SpanTree.MaxOpen + extra, sent.Count);
    }

    [Fact]
    public void ARequestWithoutASpanLeavesRoomForLaterOnes()
    {
        var tree = Tree([], out var leaf, out _);
        SpanRequest request = new("Name", SpanKind.Internal, []);
        for (int i = 0; i < SpanTree.MaxOpen; i++)
        {
            tree.Request(i.ToString(), request);
            if (i % 2 == 0) tree.Take(i.ToString(), null);
            else tree.Forget(i.ToString());
        }
        tree.Request("Last", request);
        Assert.Equal("Name", tree.Details(tree.Observe(leaf("Last"), DateTime.UtcNow)!)!.Name);
    }

    [Fact]
    public void ALongLoopKeepsNoClosedActivity()
    {
        int peak = 0, sent = 0;
        ExtensionDispatchTrackingParticipant? dispatcher = null;
        var recorder = new SpanRecorder { Keep = false, Received = _ =>
        {
            sent++;
            peak = Math.Max(peak, dispatcher!.OpenSpans);
        } };
        var root = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, 2000)),
            Body = new ActivityAction<int> { Handler = new Sequence { Activities = { new Sequence() } } }
        };
        dispatcher = new(root, false, ExtensionRegistry.ForHost([recorder]), Settings("""{"successPercent":100,"exclude":[]}"""));
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(Timeout);

        // One span per activity plus the job. Only the ancestors of a sent span are still open.
        Assert.InRange(sent, 4002, 5000);
        Assert.InRange(peak, 1, 4);
        Assert.Equal(0, dispatcher.OpenSpans);
    }

    [Fact]
    public void AHostThatTracksASubtreeExportsOnlyThatSubtree()
    {
        int peak = 0;
        ExtensionDispatchTrackingParticipant? dispatcher = null;
        var recorder = new SpanRecorder { Received = _ => peak = Math.Max(peak, dispatcher!.OpenSpans) };
        var part = new Sequence { DisplayName = "Part", Activities = { Work("Inside") } };
        var root = Workflow(new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => Enumerable.Range(0, 50)),
            Body = new ActivityAction<int> { Handler = Work("Outside") }
        }, part);
        dispatcher = new(part, false, ExtensionRegistry.ForHost([recorder]), Settings(Everything));
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(Timeout);

        var job = AssertOneTree(recorder.Spans);
        Assert.Equal("Part", job.Name);
        Assert.Equal(["Part"], ChildrenOf(recorder.Spans, job));
        Assert.Contains("Inside", ChildrenOf(recorder.Spans, recorder.Spans.Single(span => span.Name == "Part" && !span.IsJob)));
        Assert.DoesNotContain(recorder.Spans, span => span.Name == "Outside");
        // Activities outside the subtree have no definition here. The tree lets go of them when they end.
        Assert.InRange(peak, 1, 5);
    }

    [Fact]
    public void ArgumentsReachASpanOnlyIfTheRunAndTheSinkAllowThem()
    {
        var root = Workflow(new WriteMessage { DisplayName = "Write", Message = "4111111111111111 and more" });
        SpanRecord Write(bool run, bool sink)
        {
            var recorder = new SpanRecorder { CapturesArguments = sink };
            new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: run, projectSettings: Settings(Everything)).Invoke(Timeout);
            return recorder.Spans.Single(span => span.Name == "Write");
        }

        Assert.Equal("411111******1111 and more", Write(run: true, sink: true).Arguments!["Message"]);
        Assert.Empty(Write(run: false, sink: true).Arguments!);
        Assert.Null(Write(run: true, sink: false).Arguments);
    }

    [Fact]
    public void AnActivityThatNeverRanReportsNoInputs()
    {
        var root = Workflow(Handle<DivideByZeroException>(new Both { DisplayName = "Both", First = Sum(), Second = Broken() }));
        var recorder = new SpanRecorder { CapturesArguments = true };
        new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true, projectSettings: Settings(Everything)).Invoke(Timeout);
        // The runtime would report zero for the input that it could not evaluate.
        Assert.Null(recorder.Spans.Single(span => span.Name == "Both").Arguments);
        Assert.Equal("0", recorder.Spans.Single(span => span.Name == "Broken").Arguments!["Right"]);
    }

    [Theory]
    [InlineData(false, false, 3)]
    [InlineData(true, true, 0)]
    // Another extension reads the arguments. A sink that never sends them does not pay for them.
    [InlineData(true, false, 3)]
    public void CapturedArgumentsCountTowardsTheBufferLimit(bool run, bool sink, int expected)
    {
        // The names alone stay far below this limit. Two messages cross it.
        var root = Workflow(Enumerable.Range(1, 3)
            .Select(i => new WriteMessage { DisplayName = $"Write {i}", Message = new string('x', 400) }).ToArray<Activity>());
        var recorder = new SpanRecorder { CapturesArguments = sink };
        var reader = new ArgumentReader();
        new WorkflowInvoker(root).UseSuperExtensions(root, [reader, recorder], captureArguments: run,
            projectSettings: Settings("""{"slowest":4096,"exclude":[],"bufferBytes":2500}""")).Invoke(Timeout);
        Assert.Equal(run ? 3 : 0, reader.Seen);

        AssertOneTree(recorder.Spans);
        Assert.Contains(recorder.Spans, span => span.Name == "Main");
        Assert.Equal(expected, recorder.Spans.Count(span => span.Name.StartsWith("Write", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(1000, true)]
    public void ExceptionMessagesCountTowardsTheBufferLimit(int longest, bool full)
    {
        // The messages arrive after their activities, so each one counts with its greatest length.
        var root = Workflow(Handle<Exception>(new Fail()), Handle<Exception>(new Fail()));
        var spans = Run(root, new()
        {
            [Volume] = """{"slowest":4096,"exclude":[],"bufferBytes":6000}""",
            [SuperExtensionsSettingKeys.MaxValueLength] = longest
        }).Spans;
        Assert.Equal(full, spans[0].Run.Volume.UsedFallback);
        // A run with a fault keeps everything, also beyond the limit.
        Assert.Equal(2, spans.Count(span => span.Fault != null));
    }

    [Fact]
    public void NamesAndMessagesFollowTheRedactionPolicy()
    {
        var root = Workflow(Handle<Exception>(new Fail(new Exception("Mail buyer@example.org")) { DisplayName = "Order for buyer@example.org" }));
        var spans = Run(root, new() { [Volume] = Everything, [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"mask"}""" }).Spans;
        Assert.DoesNotContain("buyer@", string.Join(' ', spans.SelectMany(Text)));
        Assert.DoesNotContain("buyer@", spans.Single(span => span.Fault != null).Fault!.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ABlankDisplayNameFallsBackToTheActivityType(string name)
    {
        // The runtime itself refuses to track a root whose name is empty.
        var root = Workflow(Work(name));
        root.DisplayName = " ";
        var spans = Run(root, new() { [Volume] = Everything }).Spans;

        var job = AssertOneTree(spans);
        Assert.Equal("Workflow", job.Name);
        Assert.Equal(["Sequence"], ChildrenOf(spans, job));
        Assert.Equal(["WriteMessage"], ChildrenOf(spans, "Sequence"));
    }

    [Fact]
    public void AnUnusedOrFailingSinkCannotAffectTheWorkflowOrAnotherSink()
    {
        var off = new SpanRecorder { AcceptsSpans = false };
        Assert.Equal(WorkflowEvents.None, ((IWorkflowEventExtension)off).Subscriptions);
        var broken = new SpanRecorder { Name = "Broken", Received = _ => throw new InvalidOperationException("private detail") };
        var healthy = new SpanRecorder { Name = "Healthy" };
        var root = Workflow(Work("First"), Work("Second"), Work("Third"), Work("Fourth"), Work("Fifth"), Work("Sixth"));
        var messages = new List<string>();
        var dispatcher = new ExtensionDispatchTrackingParticipant(root, false,
            new ExtensionFailureTracker(threshold: 2, log: (message, _) => messages.Add(message)),
            supplied: ExtensionRegistry.ForHost([off, broken, healthy]));
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(dispatcher);
        invoker.Invoke(Timeout);

        Assert.Empty(off.Spans);
        Assert.Equal(0, off.Flushes);
        Assert.Equal(2, broken.Spans.Count);
        AssertOneTree(healthy.Spans);
        Assert.Equal(1, healthy.Flushes);
        Assert.Contains(messages, message => message.Contains(nameof(ISpanSink.OnSpan)));
        Assert.DoesNotContain(messages, message => message.Contains("private detail"));

        Assert.Equal(0, new ExtensionDispatchTrackingParticipant(root, false, ExtensionRegistry.ForHost([off])).OpenSpans);
    }

    [Fact]
    public void ANewBindingDropsUnsentSpansAndFinishesOneTree()
    {
        // The second host settings replace the first policy, so nothing prepared under it may leave.
        var root = Workflow(Work("Old"), new SuperInitialize { DisplayName = "Initialize" }, Work("Current"));
        var recorder = Observe(root, new() { [Volume] = EverythingAtTheEnd }, out var invoker);
        invoker.Invoke(Timeout);

        var job = AssertOneTree(recorder.Spans);
        Assert.DoesNotContain(recorder.Spans, span => span.Name == "Old");
        Assert.Equal(["Current", "Initialize"], ChildrenOf(recorder.Spans, "Main").Where(name => name is "Current" or "Initialize").Order());
        Assert.Equal(["Main"], ChildrenOf(recorder.Spans, job));
    }

    [Theory]
    [InlineData(Everything, true)]
    [InlineData(EverythingAtTheEnd, true)]
    [InlineData(Everything, false)]
    [InlineData(EverythingAtTheEnd, false)]
    public void APausedRunExportsNothingItMissed(string volume, bool retry)
    {
        const string lookup = "Example.Lookup";
        var host = JobRuntime.Create(ExecutorFeatureKeys.Settings);
        host.Settings = new DictionarySettingsReader(new() { [lookup] = "asset:Missing", [Volume] = volume });
        var root = Workflow(new SuperInitialize(), Work("Before"),
            new Sequence { DisplayName = "Pause", Activities = { new ReadFailure(lookup), Work("During") } });
        if (retry)
        {
            var values = new Dictionary<string, string> { ["Missing"] = "bound" };
            root.Activities.Add(new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => values) });
            root.Activities.Add(Work("After"));
        }
        var recorder = new SpanRecorder();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder]);
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(Timeout);

        Assert.DoesNotContain(recorder.Spans, span => span.Name is "During" or "Pause");
        // Immediate selection has already sent the first span. Its parent must keep the ID it named.
        Assert.Equal(volume == Everything ? 1 : 0, recorder.Spans.Count(span => span.Name == "Before"));
        Assert.Equal(retry ? 1 : 0, recorder.Flushes);
        if (!retry)
        {
            Assert.DoesNotContain(recorder.Spans, span => span.IsJob);
            return;
        }
        var job = AssertOneTree(recorder.Spans);
        Assert.Equal(["Main"], ChildrenOf(recorder.Spans, job));
        Assert.Contains("After", ChildrenOf(recorder.Spans, "Main"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewSettingsInAHandlerKeepTheFailedParentOfSentSpans(bool pause)
    {
        const string lookup = "Example.Lookup";
        var host = JobRuntime.Create(ExecutorFeatureKeys.Settings);
        host.Settings = new DictionarySettingsReader(new()
        {
            [lookup] = "asset:Missing", [Volume] = Everything, [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"mask"}"""
        });
        // The loop fails after its first item, so a span that names it has left. Its own span waits for the handler.
        var loop = Loop("Rows of buyer@example.org");
        loop.Values = new InArgument<IEnumerable<int>>(_ => OneThenError());
        var values = new Dictionary<string, string> { ["Missing"] = "bound" };
        var handler = new Sequence { DisplayName = "Handler", Activities = { new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => values) } } };
        var attempt = new Sequence { DisplayName = "Attempt", Activities = { loop } };
        var root = Workflow(Handle<IOException>(attempt, handler), Work("After"));
        if (pause)
        {
            // No sent span names Main before the pause. It still has to keep its identity.
            attempt.Activities.Insert(0, new SuperInitialize());
            handler.Activities.Insert(0, new ReadFailure(lookup));
        }
        var recorder = new SpanRecorder { CapturesArguments = true };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], captureArguments: true, projectSettings: Settings(Everything));
        invoker.Extensions.Add(host.Executor);
        invoker.Invoke(Timeout);

        AssertOneTree(recorder.Spans);
        Assert.Equal(["After", "TryCatch"], ChildrenOf(recorder.Spans, "Main").Order());
        var failed = recorder.Spans.Single(span => span.Name.StartsWith("Rows of", StringComparison.Ordinal));
        Assert.Equal(["Body"], ChildrenOf(recorder.Spans, failed));
        Assert.True(failed.Failed);
        Assert.Equal(typeof(IOException).FullName, Value(failed, Names.ErrorType));
        Assert.True(failed.Fault!.Handled);
        // The text comes from the new settings, and nothing that the earlier ones allowed is left.
        Assert.DoesNotContain("buyer@", failed.Name);
        Assert.Null(failed.Fault.Message);
        Assert.Null(failed.Arguments);
    }

    private static IEnumerable<int> OneThenError()
    {
        yield return 1;
        throw new IOException("Row of buyer@example.org");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void OnlyTheNamedParentOutlivesTheSettingsThatFilteredIt(bool? decidedBefore)
    {
        var sent = new List<SpanRecord>();
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        var parent = tree.Observe(leaf("Parent"), now)!;
        tree.Schedule(leaf("Parent"), leaf("Child"));
        var child = tree.Observe(leaf("Child"), now)!;
        tree.Close(child, new(now, ActivityStates.Closed, "Child"), awaitFault: true);
        tree.Keep(child);
        tree.Commit(run);
        var other = tree.Observe(leaf("Other"), now)!;
        foreach (var node in new[] { parent, other })
        {
            tree.Keep(node);
            tree.Close(node, new(now, ActivityStates.Faulted, "Secret", "Secret", new Dictionary<string, object?>()), awaitFault: true);
            tree.FaultRaised(node.Instance!, new("Secret", FaultKind.System, now));
            if (decidedBefore == true) tree.FaultDecided(node.Instance!, handled: true, new("Secret", FaultKind.System, now, true));
        }

        tree.Reset(paused: false);
        // Another fault in the handler says nothing about this one.
        tree.FaultRaised("Later", new("Unrelated", FaultKind.System, now));
        if (decidedBefore == false) tree.FaultDecided("Parent", handled: true, new("New", FaultKind.System, now, true));
        tree.Commit(run, force: true);

        Assert.Equal(["Child", "Filtered again"], sent.Select(span => span.Name));
        Assert.Equal(sent[1].SpanId, sent[0].ParentSpanId);
        Assert.Equal(decidedBefore == false ? "New" : SpanTree.OtherError, Value(sent[1], Names.ErrorType));
        Assert.DoesNotContain("Secret", Text(sent[1]));
        Assert.Null(sent[1].Arguments);
        Assert.Equal(0, tree.UndecidedCount);
    }

    [Fact]
    public void NewSettingsForgetTheTextOfLinksAndKeepTheLinks()
    {
        List<SpanRecord> sent = [];
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        Assert.True(TraceContext.TryParse("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", null, out var producer, out _));
        tree.Schedule(leaf("Item"), leaf("Step"));
        tree.Link(tree.Observe(leaf("Step"), now), new(producer, "Secret", "Secret"), _ => true);
        tree.Link(null, new(producer, "Secret", "Secret"), _ => true);
        tree.FaultRaised("Step", new("Secret", FaultKind.System, now));

        tree.Reset(paused: false);
        tree.Close(tree.Observe(leaf("Item"), now)!, new(now, ActivityStates.Canceled), awaitFault: false);
        tree.Commit(run, force: true);
        sent.Add(tree.Job(run, "Job", now, now, null, unhandled: false));

        Assert.Equal(["process", "Job"], sent.Select(span => span.Name));
        Assert.All(sent, span => Assert.Equal(new SpanLink(producer), Assert.Single(span.Links)));
        Assert.True(sent[0].Failed);
        Assert.DoesNotContain("Secret", string.Concat(sent.Select(Text)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACanceledConsumerFailsOnlyIfItsFaultIsStillOpen(bool handledInside)
    {
        List<SpanRecord> sent = [];
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        Assert.True(TraceContext.TryParse("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", null, out var producer, out _));
        tree.Schedule(leaf("Item"), leaf("Step"));
        tree.Link(tree.Observe(leaf("Step"), now), new(producer), _ => true);
        tree.FaultRaised("Step", null);
        if (handledInside) tree.FaultDecided("Step", handled: true, null);
        tree.Close(tree.Observe(leaf("Item"), now)!, new(now, ActivityStates.Canceled), awaitFault: false);
        tree.Commit(run, force: true);
        Assert.Equal(!handledInside, Assert.Single(sent, span => span.IsConsumer).Failed);
        // A rule hides the source, and so also the type of its exception.
        Assert.Equal(handledInside ? null : SpanTree.OtherError, sent[^1].Attributes.FirstOrDefault(pair => pair.Key == Names.ErrorType).Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHiddenFaultWaitsOnlyInsideAConsumer(bool linked)
    {
        List<SpanRecord> sent = [];
        var tree = Tree(sent, out var leaf, out var run);
        var now = DateTime.UtcNow;
        Assert.True(TraceContext.TryParse("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", null, out var producer, out _));
        foreach (var item in new[] { "First", "Second" })
        {
            tree.Schedule(leaf(item), leaf(item + " step"));
            if (linked) tree.Link(tree.Observe(leaf(item + " step"), now), new(producer), _ => true);
            tree.Close(tree.Observe(leaf(item + " step"), now)!, null, awaitFault: true, faulted: true);
        }
        Assert.Equal(linked ? 2 : 0, tree.UndecidedCount);
        tree.FaultRaised("First step", null);
        tree.FaultDecided("First step", handled: true, null);
        // Without a fault record of its own, the host stopped the second one.
        foreach (var item in new[] { "First", "Second" })
            tree.Close(tree.Observe(leaf(item), now)!, linked ? new(now, ActivityStates.Closed) : null, awaitFault: false);
        tree.Commit(run);
        Assert.Equal((0, 0), (tree.UndecidedCount, tree.OpenCount));
        Assert.Equal(linked ? 2 : 0, sent.Count);
        Assert.DoesNotContain(sent, span => span.Failed);
    }

    /// <summary>A tree without a dispatcher. Each instance of the leaf runs directly below the job.</summary>
    private static SpanTree Tree(List<SpanRecord> sent, out Func<string, ActivityInfo> leaf, out RunContext run)
    {
        var definition = new Sequence();
        WorkflowInspectionServices.CacheMetadata(definition);
        leaf = instance => new ActivityInfo("Leaf", definition.Id, instance, typeof(Sequence).FullName!);
        run = new RunContext(Guid.NewGuid(), new(), ValueRedaction.Default);
        return new(id => id == definition.Id ? new(definition, 0, null) : null, _ => true, _ => ("Filtered again", null), sent.Add);
    }

    private static Sequence Workflow(params Activity[] steps)
    {
        var root = new Sequence { DisplayName = "Main" };
        foreach (var step in steps) root.Activities.Add(step);
        return root;
    }

    private static WriteMessage Work(string name) => new() { DisplayName = name, Message = "Hello" };

    // The runtime evaluates this expression without an activity instance of its own.
    private static WriteMessage WithBrokenText(string name) => new() { DisplayName = name, Message = new InArgument<string>(_ => Unreadable()) };

    private static string Unreadable() => throw new FormatException();

    // These run as activities below the one that owns them.
    private static Add<int, int, int> Sum() => new() { DisplayName = "Sum", Left = 1, Right = 2 };

    private static Divide<int, int, int> Broken() => new() { DisplayName = "Broken", Left = 1, Right = 0 };

    private static ForEach<int> Loop(string name) => new()
    {
        DisplayName = name,
        Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2, 3 }),
        Body = new ActivityAction<int>
        {
            Handler = new Sequence
            {
                DisplayName = "Body",
                Activities = { new Delay { Duration = TimeSpan.FromMilliseconds(2) }, Work("Step") }
            }
        }
    };

    private static TryCatch Handle<T>(Activity child, Activity? handler = null) where T : Exception => new()
    {
        Try = child,
        Catches = { new Catch<T> { Action = new ActivityAction<T> { Handler = handler ?? new Sequence() } } }
    };

    private static DictionarySettingsReader Settings(string volume) => new(new() { [Volume] = volume });

    private static SpanRecorder Run(Activity root, Dictionary<string, object> settings, RawRecords? raw = null)
    {
        var recorder = Observe(root, settings, out var invoker);
        if (raw != null) invoker.Extensions.Add(raw);
        invoker.Invoke(Timeout);
        Assert.Equal(1, recorder.Flushes);
        return recorder;
    }

    private static SpanRecorder Observe(Activity root, Dictionary<string, object> settings, out WorkflowInvoker invoker)
    {
        var recorder = new SpanRecorder();
        invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [recorder], projectSettings: new DictionarySettingsReader(settings));
        return recorder;
    }

    private static WorkflowApplication Host(Activity root, MemoryInstanceStore store, SpanRecorder recorder, out Task idle, out Task unloaded)
    {
        var app = new WorkflowApplication(root) { InstanceStore = store }
            .UseSuperExtensions(root, [recorder], projectSettings: Settings(Everything));
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => waiting.TrySetResult();
        app.Unloaded = _ => left.TrySetResult();
        app.Aborted = e =>
        {
            waiting.TrySetException(e.Reason);
            left.TrySetException(e.Reason);
        };
        idle = waiting.Task;
        unloaded = left.Task;
        return app;
    }

    /// <summary>One root, unique IDs, one trace, and every parent present and enclosing its children.</summary>
    private static SpanRecord AssertOneTree(IReadOnlyList<SpanRecord> spans)
    {
        var byId = spans.ToDictionary(span => span.SpanId);
        Assert.All(byId.Keys, id => Assert.Matches("^(?!0{16})[0-9a-f]{16}$", id));
        Assert.Single(spans.Select(span => span.TraceId).Distinct());
        var job = Assert.Single(spans, span => span.ParentSpanId == null);
        Assert.True(job.IsJob);
        Assert.Same(job, spans[^1]);
        foreach (var span in spans)
        {
            Assert.Equal(DateTimeKind.Utc, span.Start.Kind);
            Assert.True(span.Start <= span.End);
            Assert.False(string.IsNullOrWhiteSpace(span.Name));
            Assert.Equal(span.Attributes.Count, span.Attributes.Select(attribute => attribute.Key).Distinct().Count());
            if (span == job) continue;
            Assert.False(span.IsJob);
            var parent = byId[span.ParentSpanId!];
            Assert.True(parent.Start <= span.Start, $"{parent.Name} starts after {span.Name}");
            Assert.True(parent.End >= span.End, $"{parent.Name} ends before {span.Name}");
            int depth = 0;
            for (var current = span; current != job; current = byId[current.ParentSpanId!]) Assert.True(++depth <= spans.Count);
        }
        return job;
    }

    private static string[] ChildrenOf(IReadOnlyList<SpanRecord> spans, string parent) =>
        ChildrenOf(spans, spans.Single(span => span.Name == parent && !span.IsJob));

    private static string[] ChildrenOf(IReadOnlyList<SpanRecord> spans, SpanRecord parent) =>
        spans.Where(span => span.ParentSpanId == parent.SpanId).Select(span => span.Name).ToArray();

    private static string Instance(SpanRecord span) => (string)Value(span, Names.ActivityInstanceId)!;

    private static object? Value(SpanRecord span, string name) =>
        span.Attributes.SingleOrDefault(attribute => attribute.Key == name).Value;

    private static IEnumerable<string> Text(SpanRecord span) =>
        span.Attributes.Select(attribute => attribute.Value.ToString()!).Append(span.Name);

    private sealed class Fail(Exception? error = null) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => throw error ?? new InvalidOperationException("Bad input");
    }

    private sealed class SecretException : Exception;

    private sealed class ArgumentReader : IActivityExtension
    {
        public string Name => "Reader";
        public int Seen { get; private set; }
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) => Seen += context.Arguments.Count;
    }

    private sealed class Both : CodeActivity
    {
        public InArgument<int> First { get; set; } = null!;
        public InArgument<int> Second { get; set; } = null!;
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class WaitForValue : NativeActivity<int>
    {
        protected override bool CanInduceIdle => true;
        protected override void Execute(NativeActivityContext context) => context.CreateBookmark();
    }

    private sealed class ReadFailure(string key) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => Assert.Throws<ConfigurationFailure>(() =>
            SuperExtensions.SettingsForRun(context).TryGetValue(key, out string _));
    }

    private sealed class RawRecords : TrackingParticipant
    {
        internal Dictionary<string, string?> Parents { get; } = [];
        internal Dictionary<string, ActivityStateRecord> Started { get; } = [];
        internal Dictionary<string, ActivityStateRecord> Ended { get; } = [];
        internal WorkflowInstanceRecord? Outcome { get; private set; }

        public RawRecords() => TrackingProfile = new TrackingProfile
        {
            ImplementationVisibility = ImplementationVisibility.All,
            Queries =
            {
                new ActivityScheduledQuery(), new ActivityStateQuery { States = { "*" } },
                new WorkflowInstanceQuery { States = { WorkflowInstanceStates.Completed } }
            }
        };

        protected override void Track(TrackingRecord record, TimeSpan timeout)
        {
            if (record is ActivityScheduledRecord scheduled) Parents.Add(scheduled.Child.InstanceId, scheduled.Activity?.InstanceId);
            if (record is ActivityStateRecord state)
                (state.State == ActivityStates.Executing ? Started : Ended).Add(state.Activity.InstanceId, state);
            if (record is WorkflowInstanceRecord instance) Outcome = instance;
        }
    }

    internal class SpanRecorder : ISpanSink
    {
        private readonly TaskCompletionSource _flushed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name { get; init; } = "Spans";
        public bool AcceptsSpans { get; init; } = true;
        public bool CapturesArguments { get; init; }
        public bool Keep { get; init; } = true;
        public Action<SpanRecord>? Received { get; init; }
        public List<SpanRecord> Spans { get; } = [];
        public int Flushes { get; private set; }
        public Task Flushed => _flushed.Task;
        public bool AppliesTo(Activity activity) => false;

        public void OnSpan(SpanRecord span)
        {
            // Everything has to arrive before the sink spends its flush budget.
            Assert.Equal(0, Flushes);
            if (Keep) Spans.Add(span);
            Received?.Invoke(span);
        }

        public void FlushSpans()
        {
            Flushes++;
            _flushed.TrySetResult();
        }
    }

    private sealed class QuietRecorder : SpanRecorder, ISpanSink
    {
        WorkflowEvents IWorkflowEventExtension.Subscriptions => WorkflowEvents.None;
    }

    public sealed class DiscoveredSpans : ISpanSink
    {
        [ThreadStatic] internal static DiscoveredSpans? Last;
        internal List<SpanRecord> Spans { get; } = [];
        public DiscoveredSpans() => Last = this;
        public string Name => "Discovered spans";
        bool ISpanSink.AcceptsSpans => true;
        void ISpanSink.OnSpan(SpanRecord span) => Spans.Add(span);
        void ISpanSink.FlushSpans() { }
        public bool AppliesTo(Activity activity) => false;
    }

    // A Start Span can stay open for hours and repeat a request, so the limits must also hold for what it remembers.
    [Fact]
    public void ASpanRemembersNoTextThatItNoLongerHas()
    {
        var details = new SpanDetails();
        for (int i = 0; i < 1000; i++) Assert.True(details.Add(Request("name" + i, "state", "value" + i)));
        Assert.Equal(["name999", "value999"], details.Changed.Order());
        // The same text in another place stays.
        Assert.True(details.Add(Request("name999", "other", "value999")));
        Assert.True(details.Add(new(null, SpanKind.Internal, [new("state", 7L)])));
        Assert.Equal(["name999", "value999"], details.Changed.Order());

        string large = new('a', 100_000);
        SpanEvent Event(string value) => new("event", DateTime.UnixEpoch, [new("text", value)], new("System.Exception", default, DateTime.UnixEpoch, Message: value + "!"));
        Assert.False(details.Add(new(null, SpanKind.Internal, [], Event(large)) { Changed = [large, large + "!"] }));
        Assert.True(details.Add(new(null, SpanKind.Internal, [], Event("small")) { Changed = ["event", "small", "small!"] }));
        Assert.Equal(["event", "name999", "small", "small!", "value999"], details.Changed.Order());

        details.Protect(1, text => text);
        Assert.Empty(details.Changed);
        Assert.Equal(ValueRedaction.RedactedValue, details.Name);
        Assert.Equal([7L, ValueRedaction.RedactedValue], details.Attributes.Select(pair => pair.Value));
        var item = Assert.Single(details.Events);
        Assert.Equal((ValueRedaction.RedactedValue, ValueRedaction.RedactedValue), (item.Name, item.Exception!.Message));

        static SpanRequest Request(string name, string key, string value) => new(name, SpanKind.Internal, [new(key, value)]) { Changed = [name, value] };
    }
}
