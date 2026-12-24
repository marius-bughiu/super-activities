using System.Activities;
using System.Activities.Tracking;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.Extensions.Tests;

public sealed class SuperCodeTests
{
    [Fact]
    public void AStepReportsItsStartItsEndAndItsDuration()
    {
        var events = new Recorder();
        using (var run = Begin(events))
        {
            Assert.Equal(7, SuperCode.Step("Count", () =>
            {
                Thread.Sleep(20);
                return 7;
            }));
            run.Complete();
        }

        Assert.Equal(["run started", "Main Executing", "Count Executing", "Count Closed", "Main Closed", "run Closed"], events.Log);
        var closed = events.Closed("Count");
        Assert.InRange(closed.Duration!.Value.TotalMilliseconds, 15, 5000);
        Assert.Equal(typeof(CodeStep).FullName, closed.Activity.TypeName);
        Assert.Null(events.Started("Count").Duration);
        Assert.True(events.Closed("Main").IsRoot);
        Assert.Empty(closed.Arguments);
        Assert.All(events.Contexts, item => Assert.Equal(events.Contexts[0].Run, item.Run));
        // The numbers order the records of a run.
        Assert.Equal(events.Contexts.Select(item => item.RecordNumber).Order(), events.Contexts.Select(item => item.RecordNumber));
    }

    [Fact]
    public async Task AsyncStepsKeepTheirParentsAcrossAwaitsAndInParallel()
    {
        var events = new Recorder();
        using var run = Begin(events);
        await SuperCode.Step("Outer", async () =>
        {
            await Task.Yield();
            using var gate = new Barrier(4);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i => SuperCode.Step($"Branch {i}", () => Task.Run(async () =>
            {
                gate.SignalAndWait(TimeSpan.FromSeconds(10));
                await Task.Delay(5);
                Assert.Equal(i, await SuperCode.Step($"Leaf {i}", async () =>
                {
                    await Task.Yield();
                    return i;
                }));
            }))));
            SuperCode.Step("After", () => { });
        });
        SuperCode.Step("Sibling", () => { });
        run.Complete();

        var root = events.Started("Main").Activity.InstanceId;
        var outer = events.Started("Outer");
        Assert.Equal(root, outer.ParentInstanceId);
        Assert.Equal(1, outer.Depth);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(outer.Activity.InstanceId, events.Started($"Branch {i}").ParentInstanceId);
            Assert.Equal(events.Started($"Branch {i}").Activity.InstanceId, events.Closed($"Leaf {i}").ParentInstanceId);
        }
        Assert.Equal(outer.Activity.InstanceId, events.Started("After").ParentInstanceId);
        Assert.Equal(root, events.Started("Sibling").ParentInstanceId);
    }

    [Fact]
    public async Task AFailedStepRethrowsTheSameExceptionAndIsReportedOnce()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var error = new InvalidOperationException("Original");
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => SuperCode.Step("Outer", () => SuperCode.Step("Inner", () => Fail(error)))));
        Assert.Contains(nameof(Fail), error.StackTrace);
        run.Complete(error);

        var other = new Recorder();
        using var second = Begin(other);
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => SuperCode.Step("Async", async () =>
        {
            await Task.Yield();
            Fail(error);
        })));
        second.Complete(error);

        Assert.Equal(["Inner Faulted", "Outer Faulted", "fault Inner handled=False", "Main Faulted", "run Faulted"], events.Log.TakeLast(5));
        var fault = Assert.Single(events.Faults);
        Assert.Equal((typeof(InvalidOperationException).FullName, "Original"), (fault.Exception.TypeName, fault.Exception.Message));
        Assert.False(Assert.Single(other.Faults).Handled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStepThatAlwaysThrowsStopsTheCallerWithoutAnAwait(bool observed)
    {
        var events = new Recorder();
        using var run = observed ? Begin(events) : null;
        var target = run ?? CodedRun.None;
        bool reached = false;
        void Execute()
        {
            // C# prefers Func<Task> to Action for a lambda that never returns. Nothing warns about the ignored task.
            target.Step("Reject", () => { throw new InvalidOperationException("Rejected"); });
            reached = true;
        }

        var error = Assert.Throws<InvalidOperationException>(Execute);
        Assert.False(reached);
        Assert.Contains(nameof(Execute), error.StackTrace);
        if (!observed) return;
        void Again() => SuperCode.Step("Static", () => throw error);
        Assert.Throws<InvalidOperationException>(Again);
        SuperCode.Step("Next", () => { });
        run!.Complete(error);
        Assert.Equal(["Reject Faulted", "Static Faulted"], events.Log.Where(line => line is "Reject Faulted" or "Static Faulted"));
        Assert.Equal(events.Started("Main").Activity.InstanceId, events.Started("Next").ParentInstanceId);
        // The same exception came back twice. The last step ended the run.
        Assert.Equal([("Static", false), ("Reject", true)], events.Faults.Select(item => (item.FaultSource.Name, item.Handled)));
    }

    [Fact]
    public async Task ASynchronousMethodThatReturnsATaskLeavesItsCallerOutsideTheStep()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var pending = new TaskCompletionSource<int>();
        var step = SuperCode.Step("Open", () =>
        {
            SuperCode.Step("Inside", () => { });
            return pending.Task;
        });
        SuperCode.Step("Beside", () => { });
        pending.SetResult(3);
        Assert.Equal(3, await step);
        run.Complete();

        Assert.Equal(events.Started("Open").Activity.InstanceId, events.Started("Inside").ParentInstanceId);
        Assert.Equal(events.Started("Main").Activity.InstanceId, events.Started("Beside").ParentInstanceId);
        Assert.Equal("Closed", events.Closed("Open").State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAggregateExceptionKeepsTheOutcomeAndPrivacyOfItsSteps(bool caught)
    {
        // Parallel.ForEach and Wait each add one level.
        var events = new Recorder();
        using var run = Begin(events);
        void Execute() => SuperCode.Step("Outer", () => Parallel.ForEach([1], _ =>
            SuperCode.Step("Private: account", async () =>
            {
                await Task.Yield();
                Fail(new FormatException("Secret detail"));
            }).Wait()));

        var error = Assert.Throws<AggregateException>(() =>
        {
            if (caught) SuperCode.Step("Handler", () => { Assert.Throws<AggregateException>(Execute); });
            Execute();
        });
        run.Complete(error);

        Assert.Equal(caught ? [true, false] : [false], events.Faults.Select(item => item.Handled));
        Assert.All(events.Faults, item => Assert.Equal(("Private: account", typeof(FormatException).FullName, null),
            (item.FaultSource.Name, item.Exception.TypeName, item.Exception.Message)));
        Assert.Equal("run Faulted", events.Log[^1]);
    }

    [Fact]
    public void EveryParallelStepThatEndedTheRunIsUnhandled()
    {
        var events = new Recorder();
        var spans = new SpanTreeTests.SpanRecorder();
        using var run = CodedRun.Begin("Main", extensions: [events, spans]);
        using var gate = new Barrier(2);
        var error = Assert.Throws<AggregateException>(() => Parallel.Invoke(
            () => SuperCode.Step("First", () => { gate.SignalAndWait(TimeSpan.FromSeconds(10)); throw new ArgumentException("One"); }),
            () => SuperCode.Step("Second", () => { gate.SignalAndWait(TimeSpan.FromSeconds(10)); throw new FormatException("Two"); })));
        run.Complete(error);

        Assert.Equal([("First", false, "One"), ("Second", false, "Two")],
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)).OrderBy(item => item.Name));
        Assert.Equal([false, false], spans.Spans.Where(span => span.Fault != null).Select(span => span.Fault!.Handled));
        Assert.All(spans.Spans, span => Assert.True(span.Failed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepThatWaitsForOtherStepsAddsNoFault(bool scoped)
    {
        var events = new Recorder();
        var spans = new SpanTreeTests.SpanRecorder();
        using var run = CodedRun.Begin("Main", extensions: [events, spans]);
        Task[] tasks =
        [
            SuperCode.Step("First", async () => { await Task.Yield(); Fail(new ArgumentException("One")); }),
            SuperCode.Step("Second", async () => { await Task.Yield(); Fail(new FormatException("Two")); })
        ];
        void Wait() => SuperCode.Step("Wait", () => Task.WaitAll(tasks));
        var error = Assert.Throws<AggregateException>(() =>
        {
            if (scoped) using (run.Scope("Finish")) SuperCode.Step("Outer", Wait);
            else Wait();
        });
        run.Complete(error);

        Assert.Equal([("First", false, "One"), ("Second", false, "Two")],
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)).OrderBy(item => item.Name));
        Assert.Contains("Wait Faulted", events.Log);
        Assert.Equal(["First", "Second"], spans.Spans.Where(span => span.Fault != null).Select(span => span.Name).Order());
        Assert.Equal("run Faulted", events.Log[^1]);
    }

    [Fact]
    public void AStepThatWaitsForMoreThanStepsReportsTheRest()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var step = SuperCode.Step("First", async () => { await Task.Yield(); Fail(new ArgumentException("One")); });
        run.Complete(Assert.Throws<AggregateException>(() =>
            SuperCode.Step("Wait", () => Task.WaitAll(step, Task.FromException(new FormatException("Secret detail"))))));
        Assert.Equal([("First", false, "One"), ("Wait", false, null)],
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)).OrderBy(item => item.Name));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    // A canceled task beside the step is no failure.
    [InlineData(false, true)]
    public void AStepReportsWhatFailsBesideItsOwnSteps(bool fails, bool caught)
    {
        var events = new Recorder();
        var spans = new SpanTreeTests.SpanRecorder();
        using var run = CodedRun.Begin("Main", extensions: [events, spans]);
        var error = Assert.Throws<AggregateException>(() => SuperCode.Step("Outer", () => Task.WaitAll(
            SuperCode.Step("Inner", async () => { await Task.Yield(); Fail(new ArgumentException("One")); }), Plain(fails))));
        run.Complete(caught ? null : error);

        (string, bool, string?)[] expected = [("Inner", caught, "One"), ("Outer", caught, null)];
        Assert.Equal(expected.Take(fails ? 2 : 1),
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)).OrderBy(item => item.Name));
        Assert.Equal(fails ? ["Inner", "Outer"] : ["Inner"],
            spans.Spans.Where(span => span.Fault != null).Select(span => span.Name).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRunReportsWhatFailsBesideItsSteps(bool fails)
    {
        var events = new Recorder();
        var spans = new SpanTreeTests.SpanRecorder();
        using var run = CodedRun.Begin("Main", extensions: [events, spans]);
        run.Complete(Assert.Throws<AggregateException>(() => Task.WaitAll(
            SuperCode.Step("First", async () => { await Task.Yield(); Fail(new ArgumentException("One")); }), Plain(fails))));

        (string, bool, string?)[] expected = [("First", false, "One"), ("Main", false, null)];
        Assert.Equal(expected.Take(fails ? 2 : 1),
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)));
        Assert.Equal(["Main Faulted", "run Faulted"], events.Log[^2..]);
        Assert.Equal(fails ? typeof(AggregateException).FullName : null,
            Assert.Single(spans.Spans, span => span is { IsJob: false, Name: "Main" }).Fault?.Type);
    }

    private static Task Plain(bool fails) => fails ? Task.FromException(new FormatException("Secret detail"))
        : Task.FromCanceled(new CancellationToken(canceled: true));

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    public void AnExceptionThatLeavesTwoBranchesEndsTheRunOnce(bool consumerFirst, bool producerCatches, bool consumerCatches)
    {
        var events = new Recorder();
        using var run = Begin(events);
        Task? failing = null;
        var limit = TimeSpan.FromSeconds(10);
        TaskCompletionSource started = new(), consumed = new(), produced = new();
        void Catch(bool catches, Action wait)
        {
            try { wait(); }
            catch (Exception) when (catches) { }
        }
        void End(TaskCompletionSource ended, string name, Action action)
        {
            try { SuperCode.Step(name, action); }
            finally { ended.SetResult(); }
        }
        var branches = new[]
        {
            Task.Run(() => End(produced, "Producer", () =>
            {
                failing = SuperCode.Step("Read", async () => { await Task.Yield(); Fail(new FormatException("Bad")); });
                started.SetResult();
                if (consumerFirst) Assert.True(consumed.Task.Wait(limit));
                Catch(producerCatches, () => failing.GetAwaiter().GetResult());
            })),
            Task.Run(() => End(consumed, "Consumer", () =>
            {
                Assert.True((consumerFirst ? started : produced).Task.Wait(limit));
                Catch(consumerCatches, failing!.Wait);
            }))
        };
        Exception? error = Record.Exception(() => Task.WaitAll(branches));
        Assert.Equal(producerCatches && consumerCatches, error == null);
        run.Complete(error);
        var fault = Assert.Single(events.Faults);
        Assert.Equal(("Read", "Bad", error == null), (fault.FaultSource.Name, fault.Exception.Message, fault.Handled));
    }

    [Fact]
    public async Task AnotherStepThatRaisesAPrivateExceptionAgainWithholdsItsMessageToo()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var signIn = SuperCode.Step("Private: sign in", async () => { await Task.Yield(); Fail(new FormatException("Secret detail")); });
        run.Complete(await Assert.ThrowsAsync<FormatException>(() => SuperCode.Step("Load orders", async () => await signIn)));
        Assert.Equal([("Private: sign in", true, null), ("Load orders", false, null)],
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled, item.Exception.Message)).OrderByDescending(item => item.Handled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryExceptionOfAPrivateStepWithholdsItsMessage(bool inner)
    {
        var events = new Recorder();
        using var run = Begin(events);
        var second = new InvalidOperationException("Secret second", new FormatException("Secret detail"));
        // An await throws the first one only.
        await Assert.ThrowsAsync<ArgumentException>(() => SuperCode.Step("Private: sign in", () =>
            Task.WhenAll(Task.FromException(new ArgumentException("Secret first")), Task.FromException(second))));
        var again = inner ? second.InnerException! : second;
        Assert.Throws(again.GetType(), () => SuperCode.Step("Load orders", () => Fail(again)));
        Assert.Throws<TimeoutException>(() => SuperCode.Step("Send", () => Fail(new TimeoutException("Visible"))));
        run.Complete(again);
        Assert.Equal([("Load orders", null), ("Private: sign in", null), ("Send", "Visible")],
            events.Faults.Select(item => (item.FaultSource.Name, item.Exception.Message)).OrderBy(item => item.Name));
    }

    [Fact]
    public void AnAggregateExceptionFromNoStepHasNoMessage()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var error = Assert.Throws<AggregateException>(() => SuperCode.Step("Read", () =>
        {
            Task.FromException(new FormatException("Secret detail")).Wait();
        }));
        run.Complete(error);
        var fault = Assert.Single(events.Faults);
        Assert.Equal(("Read", false, typeof(AggregateException).FullName, null),
            (fault.FaultSource.Name, fault.Handled, fault.Exception.TypeName, fault.Exception.Message));
    }

    [Fact]
    public void TheStepThatCatchesAnExceptionDecidesThatItWasHandled()
    {
        var events = new Recorder();
        using var run = Begin(events);
        SuperCode.Step("Handler", () =>
        {
            // Steps in a finally block run while the exception is still on its way.
            try
            {
                try { SuperCode.Step("Bad", () => Fail(new FormatException())); }
                finally { SuperCode.Step("Clean up", () => { }); }
            }
            catch (FormatException) { SuperCode.Step("Recover", () => { }); }
        });
        Assert.Equal("fault Bad handled=True", events.Log[^2]);
        // Only the end of the run shows what happened to an exception that no step received.
        Assert.Throws<ArgumentException>(() => SuperCode.Step("Loose", () => Fail(new ArgumentException())));
        Assert.Single(events.Faults);
        run.Complete();

        Assert.Equal([("Bad", true), ("Loose", true)], events.Faults.Select(item => (item.FaultSource.Name, item.Handled)));
        Assert.Equal("run Closed", events.Log[^1]);
    }

    [Fact]
    public async Task ParallelFailuresKeepTheirOwnOutcome()
    {
        var events = new Recorder();
        using var run = Begin(events);
        // WhenAll throws the failure that comes first. That can be either of them.
        var error = await Assert.ThrowsAnyAsync<SystemException>(() => SuperCode.Step("Both", () => Task.WhenAll(
            SuperCode.Step("First", async () => { await Task.Yield(); Fail(new ArgumentException()); }),
            SuperCode.Step("Second", async () => { await Task.Yield(); Fail(new FormatException()); }))));
        run.Complete(error);

        bool first = error is ArgumentException;
        Assert.Equal([("First", !first), ("Second", first)],
            events.Faults.Select(item => (item.FaultSource.Name, item.Handled)).OrderBy(item => item.Name));
    }

    [Fact]
    public async Task AStepPassesOnTheOutcomeOfItsTaskUnchanged()
    {
        var events = new Recorder();
        using var run = Begin(events);
        Exception[] both = [new ArgumentException("One"), new FormatException("Two")];
        var tasks = both.Select(Task.FromException<int>).ToArray();
        Task several = SuperCode.Step("Several", () => (Task)Task.WhenAll(tasks)), results = SuperCode.Step("Results", () => Task.WhenAll(tasks));
        Assert.Same(both[0], await Assert.ThrowsAsync<ArgumentException>(() => several));
        Assert.Equal(both, several.Exception!.InnerExceptions);
        Assert.Equal(both, results.Exception!.InnerExceptions);

        // A task can fail with an exception that would end an async method as canceled.
        var pending = new TaskCompletionSource<int>();
        var timeout = SuperCode.Step("Timeout", () => pending.Task);
        var reported = timeout.ContinueWith(_ => events.Log.Contains("Timeout Faulted"), TaskContinuationOptions.ExecuteSynchronously);
        pending.SetException(new TaskCanceledException("", new TimeoutException()));
        Assert.True(await reported);
        Assert.Equal((TaskStatus.Faulted, 1), (timeout.Status, timeout.Exception!.InnerExceptions.Count));

        using var source = new CancellationTokenSource();
        source.Cancel();
        var stopped = new OperationCanceledException("Stopped", source.Token);
        var canceled = SuperCode.Step("Canceled", async () => { await Task.Yield(); Fail(stopped); });
        Assert.Same(stopped, await Assert.ThrowsAsync<OperationCanceledException>(() => canceled));
        Assert.True(canceled.IsCanceled);
        Assert.Null(SuperCode.Step("Nothing", () => (Task)null!));
        run.Complete();

        Assert.Equal(["Faulted", "Faulted", "Faulted", "Canceled", "Closed"], new[] { "Several", "Results", "Timeout", "Canceled", "Nothing" }
            .Select(name => events.Closed(name).State));
    }

    [Theory]
    [InlineData("await")]
    [InlineData("wait")]
    [InlineData("caught")]
    public async Task AStepWithSeveralFailuresIsOneFault(string caller)
    {
        var events = new Recorder();
        using var run = Begin(events);
        // Only the second one is a failure. An await of the step still throws the first.
        Task Start() => SuperCode.Step("Several", () => Task.WhenAll(
            Task.FromException(new OperationCanceledException()), Task.FromException(new FormatException("Two")),
            Task.FromException(new ArgumentException("Three"))));
        Exception? error = null;
        await SuperCode.Step("Outer", async () =>
        {
            await Task.Yield();
            if (caller == "wait") Start().Wait();
            else if (caller == "caught") await Assert.ThrowsAsync<OperationCanceledException>(Start);
            else await Start().ContinueWith(task => Fail(task.Exception!.InnerExceptions[^1]));
        }).ContinueWith(task => error = task.Exception?.InnerException);
        run.Complete(error);

        var fault = Assert.Single(events.Faults);
        Assert.Equal(("Several", caller == "caught", typeof(FormatException).FullName, "Two"),
            (fault.FaultSource.Name, fault.Handled, fault.Exception.TypeName, fault.Exception.Message));
        Assert.Equal("Faulted", events.Closed("Several").State);
        Assert.Equal(caller == "caught" ? "run Closed" : "run Faulted", events.Log[^1]);
    }

    [Fact]
    public void AnExceptionOutsideAnyStepBelongsToTheRun()
    {
        var events = new Recorder();
        Begin(events).Complete(new InvalidOperationException("Outside"));

        Assert.Equal(["run started", "Main Executing", "Main Faulted", "fault Main handled=False", "run Faulted"], events.Log);
        Assert.Equal("Outside", Assert.Single(events.Faults).Exception.Message);
    }

    [Fact]
    public async Task CancellationIsNoFailureButATimeoutIs()
    {
        var events = new Recorder();
        using var run = Begin(events);
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SuperCode.Step("Canceled", () => Task.Delay(1000, source.Token)));
        // HttpClient reports its timeout like this.
        Assert.Throws<TaskCanceledException>(() => SuperCode.Step("Timeout", () => Fail(new TaskCanceledException("", new TimeoutException()))));
        run.Complete();

        Assert.Equal("Canceled", events.Closed("Canceled").State);
        Assert.Equal("Faulted", events.Closed("Timeout").State);
        Assert.Equal("Timeout", Assert.Single(events.Faults).FaultSource.Name);
    }

    [Theory]
    [InlineData(false, false, "Canceled")]
    [InlineData(true, false, "Canceled")]
    [InlineData(false, true, "Faulted")]
    [InlineData(true, true, "Faulted")]
    public void ACancellationThatEndsTheRunIsNoFault(bool wrapped, bool timeout, string state)
    {
        var events = new Recorder();
        using var run = Begin(events);
        Exception error = new TaskCanceledException("", timeout ? new TimeoutException() : null);
        if (wrapped) error = new AggregateException(new OperationCanceledException(), error);
        Assert.Same(error, Record.Exception(() => SuperCode.Step("Wait", () => Fail(error))));
        run.Complete(error);

        Assert.Equal(state, events.Closed("Wait").State);
        Assert.Equal([$"Main {state}", $"run {state}"], events.Log.TakeLast(2));
        Assert.Equal(timeout ? 1 : 0, events.Faults.Count);
    }

    [Fact]
    public void ACanceledRunSettlesTheFailureThatItHandled()
    {
        var events = new Recorder();
        using var run = Begin(events);
        Assert.Throws<FormatException>(() => SuperCode.Step("Parse", () => Fail(new FormatException())));
        run.Complete(new OperationCanceledException());

        Assert.True(Assert.Single(events.Faults).Handled);
        Assert.Equal(["Main Canceled", "run Canceled"], events.Log.Where(line => line is "Main Canceled" or "run Canceled"));
    }

    [Fact]
    public void ScopesGroupStepsLikeSuperScope()
    {
        var events = new Recorder();
        using var run = Begin(events);
        using (SuperCode.Scope("Outer"))
        {
            SuperCode.Step("One", () => { });
            using (SuperCode.Scope("Inner")) SuperCode.Step("Two", () => { });
        }
        var twice = SuperCode.Scope("Twice");
        twice.Dispose();
        twice.Dispose();
        SuperCode.Step("Three", () => { });
        run.Complete();

        var outer = events.Started("Outer").Activity.InstanceId;
        Assert.Equal(outer, events.Started("One").Scope!.InstanceId);
        var two = events.Started("Two").Scope!;
        Assert.Equal((events.Started("Inner").Activity.InstanceId, outer), (two.InstanceId, two.Parent!.InstanceId));
        Assert.Null(events.Started("Outer").Scope);
        Assert.Null(events.Started("Three").Scope);
        Assert.Single(events.Contexts, item => item is { State: "Closed", Activity.Name: "Twice" });
    }

    [Fact]
    public void ALoopSharesOneDefinitionWithoutPuttingItsNameInTheId()
    {
        var events = new Recorder();
        using var run = Begin(events);
        for (int i = 0; i < 3; i++) SuperCode.Step("Private name", () => { });
        SuperCode.Step("Other", () => { });
        run.Complete();

        var steps = events.Contexts.Where(item => item is { State: "Executing", Activity.Name: "Private name" }).ToList();
        Assert.Equal(3, steps.Select(item => item.Activity.InstanceId).Distinct().Count());
        Assert.Equal("1.1", Assert.Single(steps.Select(item => item.Activity.Id).Distinct()));
        Assert.Equal("1.2", events.Started("Other").Activity.Id);
    }

    [Fact]
    public void NamesFromDataDoNotCollectDefinitions()
    {
        var events = new Recorder { Keep = false };
        using var run = Begin(events, """[{"displayName":"Item 1*","level":"Off"}]""");
        SuperCode.Step("Outer", () =>
        {
            for (int i = 0; i < 3 * CodedRun.MaxDefinitions; i++) SuperCode.Step($"Item {i}", () => { });
            Assert.InRange(run.DefinitionCount, 1, CodedRun.MaxDefinitions);
        });
        run.Complete();
        Assert.Equal(2 * (3 * CodedRun.MaxDefinitions + 2), events.Received);
        Assert.Equal(0, run.Status.UnmappedActivities);
    }

    [Fact]
    public async Task ManyNamesDoNotUncoverTheMessageOfAPendingStep()
    {
        var events = new Recorder { Keep = false };
        using var run = Begin(events);
        var ready = new TaskCompletionSource();
        Task pending;
        using (run.Scope("Private: batch"))
        using (run.Scope("Items"))
            pending = SuperCode.Step("Read", async () => { await ready.Task; Fail(new FormatException("Secret detail")); });
        // Both scopes are closed. Only the open step still depends on them.
        for (int i = 0; i <= CodedRun.MaxDefinitions; i++) SuperCode.Step($"Item {i}", () => { });
        Assert.InRange(run.DefinitionCount, 3, CodedRun.MaxDefinitions);
        ready.SetResult();
        await Assert.ThrowsAsync<FormatException>(() => pending);
        run.Complete();
        Assert.Null(Assert.Single(events.Faults).Exception.Message);
    }

    [Fact]
    public async Task ManyOpenStepsDoNotSearchAllDefinitionsEachTime()
    {
        const int Limit = CodedRun.MaxDefinitions;
        var events = new Recorder { Keep = false };
        using var run = Begin(events);
        var ready = new TaskCompletionSource();
        var pending = Enumerable.Range(0, 3 * Limit).Select(i => SuperCode.Step($"Item {i}", () => ready.Task)).ToArray();
        // Two searches found nothing to remove. The next one follows when the number has doubled again.
        Assert.Equal((3 * Limit, 4 * Limit), (run.DefinitionCount, run.NextSweep));
        ready.SetResult();
        await Task.WhenAll(pending);
        for (int i = 0; i < 2 * Limit; i++) SuperCode.Step($"Late {i}", () => { });
        Assert.InRange(run.DefinitionCount, 1, Limit);
        run.Complete();
        Assert.Equal(2 * (5 * Limit + 1), events.Received);
    }

    [Fact]
    public void ManyLooseExceptionsStayBounded()
    {
        var events = new Recorder();
        using var run = Begin(events);
        for (int i = 0; i < CodedRun.MaxFaults + 6; i++)
            Assert.Throws<FormatException>(() => SuperCode.Step("Bad", () => Fail(new FormatException())));
        Assert.Equal(6, events.Faults.Count);
        run.Complete();
        Assert.Equal(CodedRun.MaxFaults + 6, events.Faults.Count);
        Assert.All(events.Faults, item => Assert.True(item.Handled));
    }

    [Fact]
    public async Task ConcurrentRunsStaySeparate()
    {
        async Task<(Recorder Events, string Trace)> Work(string name)
        {
            var events = new Recorder();
            var run = Begin(events, name: name);
            await Task.Yield();
            for (int i = 0; i < 20; i++)
            {
                await SuperCode.Step(name + " step", async () => await Task.Yield());
                Assert.Same(run, SuperCode.Run);
            }
            run.Complete();
            return (events, run.Context!.TraceId);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => Work($"Run {i}"))));
        for (int i = 0; i < 8; i++)
        {
            Assert.All(results[i].Events.Contexts, item => Assert.StartsWith($"Run {i}", item.Activity.Name));
            Assert.Equal(42, results[i].Events.Contexts.Count);
        }
        Assert.Equal(8, results.Select(item => item.Trace).Distinct().Count());
    }

    [Fact]
    public void ANestedRunReturnsToItsCaller()
    {
        Recorder outer = new(), inner = new();
        using var run = Begin(outer);
        SuperCode.Step("Invoke", () =>
        {
            using var nested = Begin(inner, name: "Nested");
            SuperCode.Step("Inside", () => { });
            nested.Complete();
            SuperCode.Step("Afterwards", () => { });
        });
        run.Complete();

        Assert.Contains("Inside Closed", inner.Log);
        Assert.DoesNotContain("Inside Closed", outer.Log);
        Assert.Equal(outer.Started("Invoke").Activity.InstanceId, outer.Started("Afterwards").ParentInstanceId);
    }

    [Fact]
    public async Task WorkAroundANestedRunBelongsToTheStepThatBeganIt()
    {
        Recorder outer = new(), inner = new();
        using var run = Begin(outer);
        await SuperCode.Step("Invoke", async () =>
        {
            await Task.Yield();
            var release = new TaskCompletionSource();
            Task late = null!;
            using (var nested = Begin(inner, name: "Nested"))
            {
                SuperCode.Step("Inside", () =>
                {
                    late = Task.Run(async () =>
                    {
                        await release.Task;
                        SuperCode.Step("Late", () => { });
                    });
                });
                run.Step("Explicit", () => { });
                nested.Complete();
            }
            release.SetResult();
            await late;
        });
        run.Complete();

        Assert.All(["Explicit", "Late"], name =>
            Assert.Equal(outer.Started("Invoke").Activity.InstanceId, outer.Started(name).ParentInstanceId));
        Assert.Equal(["Nested Executing", "Inside Executing", "Inside Closed", "Nested Closed"], inner.Log[1..^1]);
    }

    [Fact]
    public async Task WithoutARunTheCodeStillRuns()
    {
        // The static methods use this instance when no run is open.
        var none = CodedRun.None;
        Assert.Null(none.Context);
        Assert.Equal(3, none.Step("Alone", () => 3));
        Assert.Equal(4, await none.Step("Alone", () => Task.FromResult(4)));
        await Assert.ThrowsAsync<FormatException>(() => none.Step("Alone", () => Task.FromException(new FormatException())));
        none.Scope("Alone").Dispose();
        Assert.False(none.Track("Alone"));
        Assert.Throws<ArgumentNullException>(() => none.Step("Alone", (Action)null!));
    }

    [Fact]
    public async Task WhenTheHostLosesTheAmbientRunOnlyASingleOpenOneIsUsed()
    {
        Recorder first = new(), second = new();
        // A run that an async method starts is not visible to its caller.
        static async Task<CodedRun> Start(Recorder events)
        {
            await Task.Yield();
            return Begin(events);
        }

        using var run = await Start(first);
        Assert.Null(SuperCode.Current);
        await SuperCode.Step("Found", async () =>
        {
            await Task.Yield();
            SuperCode.Step("Inside", () => { });
        });
        using (var other = await Start(second))
        {
            SuperCode.Step("Ambiguous", () => { });
            other.Step("Explicit", () => SuperCode.Step("Follows", () => { }));
        }
        run.Complete();
        Assert.Null(SuperCode.Run);

        Assert.Equal(first.Started("Found").Activity.InstanceId, first.Started("Inside").ParentInstanceId);
        Assert.DoesNotContain("Ambiguous Closed", first.Log.Concat(second.Log));
        Assert.Equal(second.Started("Explicit").Activity.InstanceId, second.Started("Follows").ParentInstanceId);
    }

    [Fact]
    public async Task LateWorkOfACompletedRunNeverMovesToAnUnrelatedRun()
    {
        Recorder first = new(), second = new();
        var release = new TaskCompletionSource();
        Task late = null!;
        async Task Work()
        {
            var run = Begin(first);
            SuperCode.Step("Start", () =>
            {
                late = Task.Run(async () =>
                {
                    await release.Task;
                    Assert.Null(SuperCode.Run);
                    SuperCode.Step("Late", () => { });
                });
            });
            run.Complete();
            await Task.Yield();
        }

        await Work();
        using var other = Begin(second, name: "Other");
        release.SetResult();
        await late;
        other.Complete();
        Assert.Equal("run Closed", first.Log[^1]);
        Assert.DoesNotContain("Late Closed", first.Log.Concat(second.Log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunThatCouldNotAttachKeepsItsCodeOutOfOtherRuns(bool hostLosesTheRun)
    {
        Recorder outer = new(), inner = new();
        CodedRun Failed() => CodedRun.Begin("Failed", extensions: [inner],
            configuration: new() { [SuperExtensionsSettingKeys.RedactionPolicy] = "not json" });
        async Task<CodedRun> FailedElsewhere()
        {
            await Task.Yield();
            return Failed();
        }

        using var run = Begin(outer);
        await SuperCode.Step("Call", async () =>
        {
            var failed = hostLosesTheRun ? await FailedElsewhere() : Failed();
            Assert.Equal(SuperAttachState.Failed, failed.Status.Attach!.State);
            Assert.Null(SuperCode.Run);
            SuperCode.Step("Step of the failed run", () => { });
            Assert.False(SuperCode.Track("Event"));
            failed.Step("Explicit", () => SuperCode.Step("Nested", () => { }));
            failed.Complete();
            failed.Dispose();
            Assert.Same(run, SuperCode.Run);
            SuperCode.Step("Afterwards", () => { });
        });
        run.Complete();

        Assert.Equal(["run started", "Main Executing", "Call Executing", "Afterwards Executing", "Afterwards Closed",
            "Call Closed", "Main Closed", "run Closed"], outer.Log);
        Assert.Empty(inner.Log);
    }

    // Both runs are open side by side, and the code names the one that reports nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExplicitStepOfAnUnattachedRunKeepsItsCodeOutOfTheRunAroundIt(bool disabled)
    {
        Recorder outer = new(), inner = new();
        CodedRun unattached;
        if (disabled) Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try
        {
            unattached = await Task.Run(() => CodedRun.Begin("Unattached", extensions: [inner], configuration: disabled ? null
                : new() { [SuperExtensionsSettingKeys.RedactionPolicy] = "not json" }));
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }

        using var run = Begin(outer);
        await run.Step("Outer", async () =>
        {
            void Nested()
            {
                using (SuperCode.Scope("Nested scope")) SuperCode.Step("Nested", () => { });
                Assert.Null(SuperCode.Run);
            }
            unattached.Step("Action", Nested);
            Assert.Equal(5, unattached.Step("Function", () => { Nested(); return 5; }));
            await unattached.Step("Task", async () => { Nested(); await Task.Yield(); Nested(); });
            Assert.Equal(6, await unattached.Step("Result", async () => { await Task.Yield(); Nested(); return 6; }));
            using (unattached.Scope("Scope")) Nested();
            Assert.Throws<FormatException>(() => unattached.Step("Fails", () => Fail(new FormatException())));
            await Assert.ThrowsAsync<FormatException>(() =>
                unattached.Step("Fails later", async () => { await Task.Yield(); Fail(new FormatException()); }));
            Assert.Same(run, SuperCode.Run);
            SuperCode.Step("Afterwards", () => { });
        });
        unattached.Complete();
        run.Complete();

        Assert.Equal(["run started", "Main Executing", "Outer Executing", "Afterwards Executing", "Afterwards Closed",
            "Outer Closed", "Main Closed", "run Closed"], outer.Log);
        Assert.Empty(inner.Log);
    }

    [Fact]
    public void TheDisableSwitchLeavesOnlyTheCode()
    {
        var previous = Environment.GetEnvironmentVariable("SUPER_DISABLED");
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try
        {
            Recorder events = new();
            using var run = Begin(events);
            using (run.Scope("Scope")) Assert.Equal(1, run.Step("Step", () => 1));
            Assert.False(run.Track("Event"));
            Assert.Throws<FormatException>(() => run.Step("Fail", () => Fail(new FormatException())));
            run.Complete(new FormatException());
            Assert.Empty(events.Log);
            Assert.Equal(SuperAttachState.Disabled, run.Status.Attach!.State);
            Assert.Null(SuperCode.Run);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", previous); }
    }

    [Fact]
    public void AnExtensionThatThrowsNeverReachesTheCode()
    {
        var events = new Recorder { Callback = () => throw new InvalidOperationException("Listener") };
        using var run = Begin(events);
        for (int i = 0; i < 20; i++) Assert.Equal(i, SuperCode.Step("Work", () => i));
        run.Complete();
        Assert.True(run.Status.ExtensionErrors > 0);
        Assert.Single(run.Status.DisabledExtensions);
    }

    [Fact]
    public void ACallbackThatRunsAStepDoesNotReportItself()
    {
        int nested = 0;
        var events = new Recorder { Callback = () => SuperCode.Step("From a callback", () => nested++) };
        using var run = Begin(events);
        SuperCode.Step("Real", () => { });
        run.Complete();

        Assert.True(nested > 0);
        Assert.DoesNotContain(events.Contexts, item => item.Activity.Name == "From a callback");
        Assert.Equal("Real Closed", events.Log[^3]);
    }

    // The extension belongs to the nested run, which starts and ends inside a step of the other one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOwnedExtensionNeverReportsToTheRunAroundIt(bool attaches)
    {
        var project = Directory.CreateTempSubdirectory();
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)(object)host;
        robot.JobInformation = FakeJobInformation.Create(project.FullName);
        robot.Settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(CollidingDisposableExtension).FullName!,
            [SuperExtensionsSettingKeys.RedactionPolicy] = attaches ? "" : "not json"
        });
        var outer = new Recorder();
        var calls = new List<string>();
        var tracked = new List<bool>();
        using var run = Begin(outer);
        CollidingDisposableExtension.Callback = name =>
        {
            calls.Add(name);
            SuperCode.Step("Static step of an extension", () => { });
            run.Step("Explicit step of an extension", () => { });
            tracked.Add(run.Track("Event of an extension"));
        };
        try
        {
            File.WriteAllText(Path.Combine(project.FullName, "project.json"), """{"dependencies":{"Super.Extensions.Tests":"1"}}""");
            var inner = run.Step("Start", () => SuperCode.Begin("Inner", host));
            Assert.Equal(attaches ? SuperAttachState.Attached : SuperAttachState.Failed, inner.Status.Attach!.State);
            run.Step("Finish", () => inner.Complete());
        }
        finally
        {
            CollidingDisposableExtension.Callback = null;
            project.Delete(recursive: true);
        }
        run.Complete();

        Assert.Equal(["constructor", "disposal"], calls);
        Assert.Equal([false, false], tracked);
        Assert.Equal(["run started", "Main Executing", "Start Executing", "Start Closed", "Finish Executing", "Finish Closed",
            "Main Closed", "run Closed"], outer.Log);
    }

    [Fact]
    public void AHostSuppliesItsOwnExtensions()
    {
        var events = new Disposable();
        for (int i = 0; i < 2; i++)
        {
            using var run = SuperCode.Begin("Import", extensions: [events]);
            SuperCode.Step("Read", () => { });
            run.Complete();
        }
        Assert.Equal(["Read", "Import", "Read", "Import"], events.Closed);
        Assert.False(events.Disposed);
        Assert.Empty(SuperExtensions.All);
        Assert.Throws<ArgumentNullException>(() => SuperCode.Begin("Import", extensions: [null!]));
        Assert.Null(SuperCode.Run);
    }

    private sealed class Disposable : IActivityExtension, IDisposable
    {
        public List<string> Closed { get; } = [];
        public bool Disposed { get; private set; }
        public string Name => "Host";
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context) => Closed.Add(context.Activity.Name);
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task WorkThatOutlivesItsStepReportsToTheNearestOpenOne()
    {
        var events = new Recorder();
        using var run = Begin(events);
        var release = new TaskCompletionSource();
        Task late = null!;
        SuperCode.Step("Short", () =>
        {
            late = Task.Run(async () =>
            {
                await release.Task;
                SuperCode.Step("Late", () => { });
            });
        });
        release.SetResult();
        await late;
        Assert.Equal(events.Started("Main").Activity.InstanceId, events.Started("Late").ParentInstanceId);

        var never = new TaskCompletionSource();
        var open = SuperCode.Step("Unfinished", () => never.Task);
        run.Complete();
        never.SetResult();
        await open;
        Assert.Equal("run Closed", events.Log[^1]);
    }

    [Fact]
    public void AnUnfinishedRunIsAborted()
    {
        var events = new Recorder();
        var run = Begin(events);
        run.Dispose();
        run.Complete();
        SuperCode.Step("Too late", () => { });
        Assert.Equal("run Aborted", events.Log[^1]);
        Assert.Null(SuperCode.Current);
    }

    [Fact]
    public void RedactionAndRulesApplyAsInAWorkflow()
    {
        var events = new Recorder();
        // The default exclusions of a UiPath project include "Private:*".
        using var run = Begin(events, """[{"displayName":"Hidden*","level":"Off"}]""");
        Assert.Throws<FormatException>(() => SuperCode.Step("Mail jo@example.com", () =>
            SuperCode.Step("Private: account", () => Fail(new FormatException("Secret detail")))));
        SuperCode.Step("Hidden step", () => { });
        run.Complete();

        Assert.DoesNotContain(events.Log, line => line.Contains("jo@example.com"));
        Assert.Null(Assert.Single(events.Faults).Exception.Message);
        Assert.False(events.Closed("Hidden step").Settings.ShouldEmit("Closed"));
    }

    [Fact]
    public void TrackSendsFilteredPropertiesToRecordSinks()
    {
        var sink = new Sink();
        using var run = Begin(sink);
        Assert.True(SuperCode.Track("Order for jo@example.com", new Dictionary<string, object?>
        {
            ["Count"] = 3, ["Password"] = "hidden-value", ["Mail"] = "jo@example.com",
            [Names.TraceId] = "forged"
        }));
        run.Complete();
        Assert.False(SuperCode.Track("Too late"));

        var record = Assert.Single(sink.Records);
        Assert.Equal("3", record.Properties["Count"]);
        Assert.Equal(run.Context!.TraceId, record.Properties[Names.TraceId]);
        Assert.Equal(run.WorkflowInstanceId.ToString("D"), record.Properties[Names.WorkflowInstanceId]);
        var text = record.Name + string.Join(' ', record.Properties.Select(item => item.Key + item.Value));
        Assert.DoesNotContain("jo@example.com", text);
        Assert.DoesNotContain("hidden-value", text);
    }

    [Fact]
    public void ARecordSinkThatUsesTheRunDoesNotReportItself()
    {
        var recorder = new Recorder();
        var nested = new List<bool>();
        var sink = new Sink { Callback = () => { if (nested.Count < 3) nested.Add(SuperCode.Track("Again")); SuperCode.Step("Inside", () => { }); } };
        using var run = CodedRun.Begin("Main", extensions: [sink, recorder]);
        Assert.True(SuperCode.Track("Event"));
        run.Complete();

        Assert.Equal([false], nested);
        Assert.Equal("Event", Assert.Single(sink.Records).Name);
        Assert.DoesNotContain(recorder.Log, line => line.StartsWith("Inside", StringComparison.Ordinal));
    }

    [Fact]
    public void TrackWithoutARecordSinkReportsThatNothingWasSent()
    {
        using var run = Begin(new Recorder());
        Assert.False(SuperCode.Track("Nobody listens"));
    }

    [Fact]
    public void AnAttachedRunHasContextStatusAndOneStartupLine()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)(object)host;
        var id = Guid.NewGuid();
        using var run = CodedRun.Begin("Main", host, id, extensions: [new Recorder()]);
        SuperCode.Step("Work", () => { });
        run.Complete();

        Assert.Equal((id, 32), (run.Context!.WorkflowInstanceId, run.Context.TraceId.Length));
        Assert.Equal((SuperAttachState.Attached, SuperAttachPath.Code), (run.Status.Attach!.State, run.Status.Attach.Path));
        Assert.Equal(SuperAttachState.Attached, SuperExtensions.GetAttachStatus(id)!.State);
        var start = Assert.Single(robot.Messages, line => line.Contains("SUPER-D001"));
        Assert.Contains("path=Code binding=initial status=Attached", start);
        Assert.Contains(nameof(Recorder), start);
        Assert.Single(robot.Messages, line => line.Contains("Super run summary"));
        Assert.DoesNotContain(robot.Entries, entry => entry.Level == System.Diagnostics.TraceEventType.Warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedAttachStopsTheRunOnlyWhenTheProjectAsksForIt(bool failJob)
    {
        var events = new Recorder();
        CodedRun Start() => CodedRun.Begin("Main", extensions: [events], projectSettings: new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.FailJobOnAttachFailure] = failJob,
        }), configuration: new() { [SuperExtensionsSettingKeys.RedactionPolicy] = "not json" });

        if (failJob)
        {
            var error = Assert.Throws<SuperAttachException>(Start);
            Assert.DoesNotContain("not json", error.ToString());
        }
        else
        {
            using var run = Start();
            Assert.Equal(5, SuperCode.Step("Still runs", () => 5));
            Assert.Null(run.Context);
            Assert.Null(run.TraceParent);
            Assert.Equal(SuperAttachState.Failed, run.Status.Attach!.State);
            run.Complete();
        }
        Assert.Empty(events.Log);
        Assert.Null(SuperCode.Current);
    }

    [Theory]
    [InlineData("""{"successPercent":100,"exclude":[]}""")]
    [InlineData("""{"slowest":4096,"exclude":[],"slowRunMs":0}""")]
    public async Task ScopesAndStepsFormOneSpanTree(string volume)
    {
        var spans = new SpanTreeTests.SpanRecorder();
        var run = CodedRun.Begin("Main", extensions: [spans], projectSettings: new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = volume,
        }));
        using (SuperCode.Scope("Batch"))
            await Task.WhenAll(Enumerable.Range(0, 3).Select(i => SuperCode.Step($"Branch {i}", async () =>
            {
                await Task.Yield();
                SuperCode.Step($"Leaf {i}", () => { });
            })));
        var error = Assert.Throws<FormatException>(() => SuperCode.Step("Outer", () => SuperCode.Step("Bad", () => Fail(new FormatException()))));
        run.Complete(error);

        var byName = spans.Spans.ToDictionary(span => span.IsJob ? "job" : span.Name);
        Assert.Equal(11, byName.Count);
        string? Parent(string name) => byName.Single(item => item.Value.SpanId == byName[name].ParentSpanId).Key;
        Assert.Equal(("job", "Main", "Batch", "Branch 2"), (Parent("Main"), Parent("Batch"), Parent("Branch 2"), Parent("Leaf 2")));
        Assert.Equal(("Main", "Outer"), (Parent("Outer"), Parent("Bad")));
        Assert.All(byName.Values, span => Assert.Equal(run.Context!.TraceId, span.Run.TraceId));
        object? Value(string name, string key) => byName[name].Attributes.FirstOrDefault(item => item.Key == key).Value;
        foreach (var name in new[] { "Bad", "Outer", "Main", "job" })
        {
            Assert.True(byName[name].Failed);
            Assert.Equal(typeof(FormatException).FullName, Value(name, Names.ErrorType));
        }
        Assert.False(byName["Batch"].Failed);
        Assert.Equal(typeof(CodeScope).FullName, Value("Batch", Names.ActivityClrType));
        Assert.Matches(@"^1\.1\.\d$", (string)Value("Branch 0", Names.ActivityId)!);
        Assert.Single(byName.Values, span => span.Fault != null);
    }

    [Theory]
    [InlineData("parameters")]
    [InlineData("environment")]
    public void ARunContinuesTheTraceOfItsCaller(string source)
    {
        const string trace = "0af7651916cd43dd8448eb211c80319c", caller = "b7ad6b7169203331";
        const string parent = $"00-{trace}-{caller}-01";
        var spans = new SpanTreeTests.SpanRecorder();
        bool environment = source == "environment";
        if (environment)
        {
            Environment.SetEnvironmentVariable("TRACEPARENT", parent);
            Environment.SetEnvironmentVariable("TRACESTATE", "a=1");
        }
        try
        {
            using var run = CodedRun.Begin("Main", trace: environment ? default : new(parent, "a=1"), extensions: [spans]);
            var sent = SuperCode.Step("Call the service", () => SuperCode.Run!.TraceParent);
            run.Complete();

            var job = Assert.Single(spans.Spans, span => span.IsJob);
            Assert.Equal((trace, caller), (job.TraceId, job.ParentSpanId));
            // The next system refers to a span that this run sends.
            Assert.Equal(($"00-{trace}-{job.SpanId}-01", "a=1"), (sent, run.TraceState));
            Assert.All(spans.Spans, span => Assert.Equal(trace, span.TraceId));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TRACEPARENT", null);
            Environment.SetEnvironmentVariable("TRACESTATE", null);
        }
    }

    // The code around a run can call the next system after it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompletedRunKeepsItsTraceContext(bool readBefore)
    {
        string trace = new('a', 32), caller = new('b', 16);
        var spans = new SpanTreeTests.SpanRecorder();
        using var run = CodedRun.Begin("Main", trace: new($"00-{trace}-{caller}-01", "a=1"), extensions: [spans]);
        var before = readBefore ? run.TraceParent : null;
        run.Complete();
        var expected = $"00-{trace}-{Assert.Single(spans.Spans, span => span.IsJob).SpanId}-01";
        Assert.Equal((expected, "a=1"), (run.TraceParent, run.TraceState));
        Assert.Equal(readBefore ? expected : null, before);
    }

    [Fact]
    public async Task ParallelBranchesReadTheSameTraceFirst()
    {
        // The IDs come into being with the first read. Repeat, because a race does not show every time.
        for (int round = 0; round < 50; round++)
        {
            var spans = new SpanTreeTests.SpanRecorder();
            using var run = CodedRun.Begin("Main", extensions: [spans]);
            using var gate = new Barrier(4);
            var read = await Task.WhenAll(Enumerable.Range(0, gate.ParticipantCount).Select(_ => Task.Factory.StartNew(() =>
            {
                gate.SignalAndWait(TimeSpan.FromSeconds(10));
                return run.TraceParent;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
            run.Complete();
            var job = Assert.Single(spans.Spans, span => span.ParentSpanId == null);
            Assert.All(read, parent => Assert.StartsWith($"00-{job.TraceId}-{job.SpanId}-", parent));
        }
    }

    [Fact]
    public void AMalformedCallerIsReportedWithoutItsValue()
    {
        var host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var run = SuperCode.Begin("Main", host, traceParent: "a customer name");
        var warning = Assert.Single(((RecordingExecutorRuntime)(object)host).Messages, line => line.Contains("SUPER-D022"));
        Assert.Contains("the parameters of SuperCode.Begin", warning);
        Assert.DoesNotContain("customer", warning);
        Assert.Equal((run.Context!.TraceId, null), (run.TraceParent!.Split('-')[1], run.TraceState));
        run.Complete();
    }

    private static CodedRun Begin(IActivityExtension extension, string? rules = null, string name = "Main") =>
        CodedRun.Begin(name, extensions: [extension], projectSettings: rules == null ? null
            : new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.ActivityRules] = rules }));

    private static void Fail(Exception error) => throw error;

    internal sealed class Recorder : IWorkflowEventExtension
    {
        public List<string> Log { get; } = [];
        public List<ExtensionExecutionContext> Contexts { get; } = [];
        public List<ActivityFaultEvent> Faults { get; } = [];
        public bool Keep { get; init; } = true;
        public Action? Callback { get; init; }
        public int Received { get; private set; }
        public string Name => nameof(Recorder);
        public WorkflowEvents Subscriptions => WorkflowEvents.All;
        public bool AppliesTo(Activity activity) => true;

        public ExtensionExecutionContext Started(string name) =>
            Contexts.Single(item => item.State == ActivityStates.Executing && item.Activity.Name == name);
        public ExtensionExecutionContext Closed(string name) =>
            Contexts.Single(item => item.State != ActivityStates.Executing && item.Activity.Name == name);

        public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);
        public void OnRunStarted(WorkflowEvent context) => Log.Add("run started");
        public void OnRunCompleted(RunCompletedEvent context) => Log.Add($"run {context.Outcome}");

        public void OnActivityFaulted(ActivityFaultEvent context)
        {
            Faults.Add(context);
            Log.Add($"fault {context.FaultSource.Name} handled={context.Handled}");
        }

        private void Add(ExtensionExecutionContext context)
        {
            Received++;
            Callback?.Invoke();
            if (!Keep) return;
            Contexts.Add(context);
            Log.Add($"{context.Activity.Name} {context.State}");
        }
    }

    internal sealed class Sink : IActivityExtension, IRunRecordSink
    {
        public List<SinkEvent> Records { get; } = [];
        public string Name => "Sink";
        public Action? Callback { get; init; }
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record)
        {
            Records.Add(record);
            Callback?.Invoke();
        }
    }
}
