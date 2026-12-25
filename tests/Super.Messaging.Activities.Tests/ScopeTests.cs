using System.Activities;
using System.Activities.Hosting;
using System.Activities.Statements;
using System.Collections;
using System.Reflection;
using Super.TestFixtures;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Messaging.Activities.Tests;

public sealed class ScopeTests
{
    // Holds one named call until the provider's token is canceled, as a slow broker does.
    private static FakeBroker Blocking(string blocked, TaskCompletionSource started) => new()
    {
        Before = async (call, token) =>
        {
            if (call != blocked) return;
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }
    };

    private static ReceiveMessages Receive() => new() { Source = "orders", MaxWait = TimeSpan.FromMinutes(10) };

    [Theory]
    [InlineData("open")]
    [InlineData("receive")]
    [InlineData("publish")]
    public async Task CancelStopsRunningWorkAndClosesTheConnectionOnce(string blocked)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var broker = Blocking(blocked, started);
        var next = false;
        var job = new Job(new Sequence
        {
            Activities =
            {
                new FakeConnection(broker, blocked == "publish"
                    ? new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => "a") } : Receive()),
                new Step(() => next = true)
            }
        }).Start();
        await started.Task.WaitAsync(Job.Limit);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        job.App.Cancel(Job.Limit);
        Assert.Equal(ActivityInstanceState.Canceled, await job.Finished);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Cancel took {watch.Elapsed}.");
        Assert.False(next);
        // A connection that never opened has nothing to close.
        Assert.Equal(blocked == "open" ? ["open"] : ["open", blocked, "close"], broker.Calls);
    }

    [Fact]
    public async Task CancelWhileRobotWorkRunsRedeliversTheMessage()
    {
        var broker = FakeBroker.With("a");
        var job = new Job(new FakeConnection(broker, Receive(), new Delay { Duration = TimeSpan.FromHours(1) })).Start();
        while (broker.Waiting.Length > 0) await Task.Delay(10);
        await job.Idle;
        job.App.Cancel(Job.Limit);
        Assert.Equal(ActivityInstanceState.Canceled, await job.Finished);
        Assert.Equal(["open", "receive", "close"], broker.Calls);
        Assert.Equal(["a"], broker.Waiting);
    }

    [Fact]
    public async Task ParallelCompletionStopsAWaitingReceive()
    {
        // The Stop pattern from the guide: a second branch ends the first one.
        var broker = new FakeBroker();
        var job = new Job(new Parallel
        {
            CompletionCondition = true,
            Branches = { new FakeConnection(broker, Receive()), new Delay { Duration = TimeSpan.FromMilliseconds(200) } }
        }).Start();
        Assert.Equal(ActivityInstanceState.Closed, await job.Finished);
        Assert.Equal("close", broker.Calls[^1]);
    }

    [Fact]
    public async Task AbortAndTerminateCloseTheConnection()
    {
        foreach (var stop in new Action<WorkflowApplication>[]
        {
            app => app.Abort("Stopped by the test."),
            app => app.Terminate("Stopped by the test.", Job.Limit)
        })
        {
            var broker = FakeBroker.With("a");
            var job = new Job(new FakeConnection(broker, Receive(), new WaitForSignal())).Start();
            await WaitForBookmark(job);
            stop(job.App);
            await Record.ExceptionAsync(() => job.Finished);
            Assert.Equal(["open", "receive", "close"], broker.Calls);
            Assert.Equal(["a"], broker.Waiting);
        }
    }

    private static async Task WaitForBookmark(Job job)
    {
        // The first idle point is the network call, so wait for the bookmark itself.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < Job.Limit)
        {
            try { if (job.App.GetBookmarks(Job.Limit).Any(item => item.BookmarkName == WaitForSignal.BookmarkName)) return; }
            catch (TimeoutException) { }
            await Task.Delay(20);
        }
        throw new TimeoutException("The workflow did not reach its bookmark.");
    }

    [Fact]
    public void TheConnectionClosesBeforeAnOuterCatchRuns()
    {
        var broker = FakeBroker.With("a");
        WorkflowInvoker.Invoke(new TryCatch
        {
            Try = new FakeConnection(broker, Receive(), new Step(() => throw new IOException("synthetic"))),
            Catches = { new Catch<IOException> { Action = new() { Handler = new Step(() => broker.Record("catch")) } } }
        }, Job.Limit);
        Assert.Equal(["open", "receive", "close", "catch"], broker.Calls);
        Assert.Equal(["a"], broker.Waiting);
    }

    [Fact]
    public void AnUnhandledErrorClosesTheConnectionBeforeTheHostSeesIt()
    {
        var broker = FakeBroker.With("a");
        Assert.Throws<IOException>(() => WorkflowInvoker.Invoke(
            new FakeConnection(broker, Receive(), new Step(() => throw new IOException("synthetic"))), Job.Limit));
        Assert.Equal(["open", "receive", "close"], broker.Calls);
        Assert.Equal(["a"], broker.Waiting);
    }

    [Theory]
    [InlineData("open", "open the connection")]
    [InlineData("receive", "receive messages")]
    [InlineData("publish", "publish the message")]
    [InlineData("peek", "peek messages")]
    public async Task ASlowBrokerFailsAfterTheScopeTimeoutEvenIfTheClientIgnoresTheToken(string blocked, string operation)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var broker = new FakeBroker { Before = (call, _) => call == blocked ? release.Task : Task.CompletedTask };
        Activity step = blocked switch
        {
            "publish" => new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => "a") },
            "peek" => new PeekMessages { Source = "orders" },
            _ => new ReceiveMessages { Source = "orders", MaxWait = TimeSpan.FromMilliseconds(50) }
        };
        var error = Assert.Throws<TimeoutException>(() => WorkflowInvoker.Invoke(
            new FakeConnection(broker, step) { Timeout = TimeSpan.FromMilliseconds(200) }, Job.Limit));
        Assert.StartsWith($"The broker did not {operation} within 00:00:00.2", error.Message);

        // A client that connects after the scope has ended must not stay open.
        release.SetResult();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (broker.Calls[^1] != "close" && watch.Elapsed < Job.Limit) await Task.Delay(10);
        Assert.Equal("close", broker.Calls[^1]);
        Assert.Single(broker.Calls, call => call == "close");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheNextCallWaitsForACanceledOneAndFailsAfterAStuckOne(bool stuck)
    {
        FakeBroker? broker = null;
        broker = new FakeBroker
        {
            Before = async (call, token) =>
            {
                if (call != "receive") return;
                try { await Task.Delay(Timeout.Infinite, token); }
                finally
                {
                    await Task.Delay(stuck ? Timeout.Infinite : 300, CancellationToken.None);
                    broker!.Record("cleaned up");
                }
            }
        };
        PublishMessage Publish() => new() { Destination = "orders", Body = new InArgument<object>(_ => "a") };
        var errors = new List<string>();
        WorkflowInvoker.Invoke(new FakeConnection(broker,
            new Parallel
            {
                CompletionCondition = true,
                Branches = { Receive(), new Delay { Duration = TimeSpan.FromMilliseconds(100) } }
            },
            Catch<BrokerException>(Publish(), errors), Catch<BrokerException>(Publish(), errors)), Job.Limit);
        // A provider never gets two calls at a time. Closing is allowed.
        Assert.Equal(stuck ? ["open", "receive", "close"]
            : ["open", "receive", "cleaned up", "publish", "publish", "close"], broker.Calls);
        Assert.Equal(stuck ? 2 : 0, errors.Count);
        Assert.All(errors, error => Assert.Contains("this connection cannot be used any more. Repeat the work in a new connection scope.", error));
    }

    private static TryCatch Catch<T>(Activity step, List<string> errors) where T : Exception
    {
        var error = new DelegateInArgument<T>();
        return new()
        {
            Try = step,
            Catches = { new Catch<T> { Action = new() { Argument = error, Handler = new Read<T>(error, value => errors.Add(value.Message)) } } }
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARepeatedSettlementNeverOverlapsTheFirstOne(bool stuck)
    {
        var (running, most) = (0, 0);
        var broker = new FakeBroker
        {
            Before = async (call, _) =>
            {
                if (call != "acknowledge") return;
                most = Math.Max(most, Interlocked.Increment(ref running));
                // The client ignores the token.
                await Task.Delay(stuck ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(2));
                Interlocked.Decrement(ref running);
            }
        };
        broker.Add("a");
        var messages = new Variable<BrokerMessage[]>("messages");
        var (timeouts, refused) = (new List<string>(), new List<string>());
        AcknowledgeMessage Acknowledge() => new() { Message = new InArgument<BrokerMessage>(context => messages.Get(context)[0]) };
        var scope = new FakeConnection(broker, new ReceiveMessages { Source = "orders", Messages = messages },
            Catch<TimeoutException>(Acknowledge(), timeouts),
            Catch<TimeoutException>(Catch<BrokerException>(Acknowledge(), refused), timeouts)) { Timeout = TimeSpan.FromSeconds(1) };
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal(1, most);
        Assert.Equal(stuck ? (1, 1, 1) : (2, 2, 0), (timeouts.Count, broker.Calls.Count(call => call == "acknowledge"), refused.Count));
        // The message was not confirmed, so it stays with the broker.
        if (stuck) Assert.Equal(["a"], broker.Waiting);
    }

    [Fact]
    public void AStuckCloseDoesNotKeepTheJobAlive()
    {
        var broker = new FakeBroker { Before = (call, _) => call == "close" ? Task.Delay(Timeout.Infinite) : Task.CompletedTask };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        WorkflowInvoker.Invoke(new FakeConnection(broker, new Sequence()), Job.Limit);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void AFailingCloseDoesNotHideASuccessfulBody()
    {
        var broker = new FakeBroker
        {
            Before = (call, _) => call == "close" ? Task.FromException(new IOException("synthetic")) : Task.CompletedTask
        };
        WorkflowInvoker.Invoke(new FakeConnection(broker, new Sequence()), Job.Limit);
        Assert.Equal(["open", "close"], broker.Calls);
    }

    [Theory]
    [InlineData("open", "open the connection")]
    [InlineData("receive", "receive messages")]
    public void ClientErrorsAreReplacedBecauseTheyCanContainSecrets(string failing, string operation)
    {
        var broker = new FakeBroker
        {
            Before = (call, _) => call == failing
                ? Task.FromException(new FormatException("synthetic-password at synthetic-host")) : Task.CompletedTask
        };
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(new FakeConnection(broker, Receive()), Job.Limit));
        Assert.Equal($"The broker client could not {operation}. Code: FormatException.", error.Message);
        Assert.Equal("FormatException", error.Code);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void AConnectionNeedsABody()
    {
        var error = Assert.Throws<InvalidWorkflowException>(() =>
            WorkflowInvoker.Invoke(new FakeConnection(new FakeBroker()) { Body = null }));
        Assert.Contains("Add at least one activity to Body.", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnActivityThatSuspendsTheJobIsRejectedBeforeTheScopeConnects(bool checksConstraints)
    {
        var broker = new FakeBroker();
        var scope = new FakeConnection(broker, Receive(), new LibraryStep());
        // Some hosts skip the constraints, so the scope checks again when it starts.
        if (!checksConstraints)
            ((IList)typeof(Activity).GetProperty("Constraints", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scope)!).Clear();
        var error = Record.Exception(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.IsType(checksConstraints ? typeof(InvalidWorkflowException) : typeof(InvalidOperationException), error);
        Assert.Contains($"'{scope.DisplayName}' cannot contain 'Wait for approval', because a job cannot be suspended while a " +
            "connection is open. Move this activity before or after the scope.", error!.Message);
        Assert.Empty(broker.Calls);
    }

    private sealed class LibraryStep : Activity
    {
        public LibraryStep() => Implementation = () => new Persist { DisplayName = "Wait for approval" };
    }

    [Fact]
    public async Task TheHostCannotUnloadAnOpenScopeButCanUnloadTheMessageAfterwards()
    {
        var broker = FakeBroker.With("a");
        var messages = new Variable<BrokerMessage[]>("messages");
        var store = new MemoryInstanceStore();
        BrokerMessage? restored = null;
        Activity Root() => new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new FakeConnection(broker, new ReceiveMessages { Source = "orders", Messages = messages }, new WaitForSignal()),
                new WaitForSignal(),
                new Read<BrokerMessage[]>(messages, value => restored = Assert.Single(value))
            }
        };
        var first = new Job(Root());
        first.App.InstanceStore = store;
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.App.Unloaded = _ => unloaded.TrySetResult();
        first.Start();
        await WaitForBookmark(first);
        // The host only sees a timeout here. No saved copy of the open connection exists.
        Assert.Throws<TimeoutException>(() => first.App.Persist(TimeSpan.FromSeconds(1)));
        Assert.Equal(["open", "receive"], broker.Calls);

        Assert.Equal(BookmarkResumptionResult.Success, first.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit));
        await WaitForBookmark(first);
        Assert.Equal(["open", "receive", "close"], broker.Calls);
        first.App.Unload(Job.Limit);
        await unloaded.Task.WaitAsync(Job.Limit);

        var second = new Job(Root());
        second.App.InstanceStore = store;
        second.App.Load(first.App.Id, Job.Limit);
        Assert.Equal(BookmarkResumptionResult.Success, second.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit));
        Assert.Equal(ActivityInstanceState.Closed, await second.Finished);
        Assert.Equal(("a", "id-a", "orders", 1), (restored!.Text, restored.MessageId, restored.Source, restored.DeliveryCount));
        Assert.Empty(restored.Headers);
    }

    [Fact]
    public async Task ACatchHandlerCanPersistTheBrokerError()
    {
        var store = new MemoryInstanceStore();
        BrokerException? restored = null;
        Activity Root()
        {
            var caught = new DelegateInArgument<BrokerException>("caught");
            var broker = new FakeBroker
            {
                Before = (call, _) => call == "open"
                    ? Task.FromException(new BrokerException("Fake broker refused the login.", "Denied")) : Task.CompletedTask
            };
            return new TryCatch
            {
                Try = new FakeConnection(broker, new Sequence()),
                Catches =
                {
                    new Catch<BrokerException>
                    {
                        Action = new()
                        {
                            Argument = caught,
                            Handler = new Sequence
                            {
                                Activities = { new WaitForSignal(), new Read<BrokerException>(new(caught), value => restored = value) }
                            }
                        }
                    }
                }
            };
        }
        var first = new Job(Root());
        first.App.InstanceStore = store;
        first.Start();
        await WaitForBookmark(first);
        first.App.Unload(Job.Limit);

        var second = new Job(Root());
        second.App.InstanceStore = store;
        second.App.Load(first.App.Id, Job.Limit);
        second.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit);
        Assert.Equal(ActivityInstanceState.Closed, await second.Finished);
        Assert.Equal(("Fake broker refused the login. Code: Denied.", "Denied"), (restored!.Message, restored.Code));
    }
}
