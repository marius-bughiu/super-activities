using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

public sealed class AcquireLockTests
{
    private readonly TestServer _server = new();
    private readonly Robot _robot = Robot.Create();
    private readonly Variable<LockHandle?> _handle = new("handle");
    private readonly Variable<bool> _wasHeld = new("wasHeld");
    private readonly List<bool> _seen = [];

    private Job Create(params Activity[] steps)
    {
        var workflow = new Sequence { Variables = { _handle, _wasHeld } };
        foreach (var step in steps) workflow.Activities.Add(step);
        return new Job(workflow, _server, _robot.Runtime);
    }

    private Job Run(params Activity[] steps) => Create(steps).Start();

    private AcquireLock Acquire(double wait = 0) =>
        Ready(new AcquireLock { Resource = "ledger", Handle = new OutArgument<LockHandle?>(_handle) }, wait);

    private Activity Release() => new Sequence
    {
        Activities =
        {
            new ReleaseLock { Handle = new InArgument<LockHandle?>(_handle), WasHeld = new OutArgument<bool>(_wasHeld) },
            new Read<bool> { Value = new InArgument<bool>(_wasHeld), Seen = _seen.Add }
        }
    };

    private Activity ReadIsHeld() => new Read<bool> { Value = new InArgument<bool>(context => _handle.Get(context)!.IsHeld), Seen = _seen.Add };

    [Fact]
    public async Task KeepsTheLockUntilItIsReleased()
    {
        var inside = 0;
        await Run(Acquire(), ReadIsHeld(), Step(() => inside = _server.Holders), Release(), ReadIsHeld(), Release()).Succeeds();
        Assert.Equal(1, inside);
        // Held, released, no longer held, and nothing left for the second release.
        Assert.Equal([true, true, false, false], _seen);
        Assert.Equal(1, _server.Releases);
        Assert.Empty(_robot.Lines);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task UsesTheSameLockAsLockScope()
    {
        await Run(Acquire(), Lock(Step(() => Assert.Fail("Two holders.")))).Fails<LockNotAcquiredException>();
        await ManualClock.Eventually(() => _server.AllClosed);
        await Run(Lock(Acquire())).Fails<InvalidOperationException>();
    }

    [Fact]
    public async Task FailedAcquireKeepsItsErrorWhenTheFinallyBlockReleases()
    {
        var other = await _server.Hold("lock", "ledger");
        var caught = false;
        // The engine runs Finally only when some Catch handles the error.
        await Run(new TryCatch
        {
            Try = new TryCatch { Try = Acquire(), Finally = Release() },
            Catches =
            {
                new Catch<LockNotAcquiredException> { Action = new ActivityAction<LockNotAcquiredException> { Handler = Step(() => caught = true) } }
            }
        }).Succeeds();
        Assert.True(caught);
        Assert.Equal([false], _seen);
        await other.CloseAsync();
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task ReportsALockThatWasLost()
    {
        await Run(Acquire(), Step(_server.Restart), Release()).Succeeds();
        Assert.Equal([false], _seen);
        Assert.StartsWith("[Super.Coordination.Activities] Release Lock lost lock ", Assert.Single(_robot.Texts(TraceEventType.Warning)));
    }

    [Fact]
    public async Task FailedReleaseWritesAWarningAndEndsNormally()
    {
        _server.Releasing = _ => throw new CoordinationStoreException("No answer.");
        await Run(Acquire(), Release()).Succeeds();
        Assert.Equal([true], _seen);
        Assert.Contains("Release Lock could not confirm the release of lock ", Assert.Single(_robot.Texts(TraceEventType.Warning)));
    }

    [Theory]
    [InlineData("end")]
    [InlineData("fault")]
    [InlineData("cancel")]
    public async Task ForgottenLockEndsWithTheWorkflow(string how)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Activity last = how switch
        {
            "end" => Step(() => { }),
            // Nothing handles this error, so the engine skips the Finally block.
            "fault" => new TryCatch { Try = Step(() => throw new InvalidOperationException()), Finally = Release() },
            _ => Forever(started.SetResult)
        };
        var job = Run(Acquire(), last);
        if (how == "cancel")
        {
            await started.Task.WaitAsync(Job.Limit);
            Assert.Equal(1, _server.Holders);
            job.App.Cancel(Job.Limit);
        }
        await job.Completed;
        await ManualClock.Eventually(() => _server.Holders == 0 && _server.AllClosed);
        Assert.Empty(_seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForgottenLockEndsWhenTheHostAbortsTheWorkflow(bool fault)
    {
        // The engine does not dispose its extensions then, and the process can live on.
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = Create(Acquire(), Async(async cancellation =>
        {
            started.SetResult(_server.Holders);
            await (fault ? Task.FromException(new InvalidOperationException()) : Task.Delay(Timeout.Infinite, cancellation));
        }));
        job.App.OnUnhandledException = _ => UnhandledExceptionAction.Abort;
        job.Start();
        Assert.Equal(1, await started.Task.WaitAsync(Job.Limit));
        if (!fault) job.App.Abort("Test");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => job.Completed);
        Assert.IsType(fault ? typeof(InvalidOperationException) : typeof(WorkflowApplicationAbortedException), error);
        await ManualClock.Eventually(() => _server.Holders == 0 && _server.AllClosed);
    }

    [Fact]
    public async Task CanceledAcquireReleasesWhatItWon()
    {
        // The answer arrives after the job was canceled.
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Acquiring = _ => answer.Task;
        var job = Run(Acquire());
        await ManualClock.Eventually(() => _server.Attempts == 1);
        job.App.Cancel(Job.Limit);
        answer.SetResult();
        await job.IsCanceled();
        await ManualClock.Eventually(() => _server.Holders == 0 && _server.AllClosed);
    }

    [Fact]
    public async Task ReleaseWithoutAHandleDoesNothing()
    {
        await Run(Release()).Succeeds();
        Assert.Equal([false], _seen);
    }

    [Fact]
    public void EndOfTheWorkflowClosesTheLocksThatItKept()
    {
        var kept = new KeptLocks();
        LeaseSession released = _server.Session(), open = _server.Session("open"), late = _server.Session("late");
        released.CloseAsync();
        kept.Keep(released);
        kept.Keep(open);
        Assert.False(open.IsClosed);
        kept.Dispose();
        Assert.True(open.IsClosed);
        // The host can abort the workflow while Acquire Lock finishes.
        kept.Keep(late);
        Assert.True(late.IsClosed);
    }

    private sealed class Read<T> : CodeActivity
    {
        public InArgument<T> Value { get; set; } = null!;
        public Action<T> Seen = null!;
        protected override void Execute(CodeActivityContext context) => Seen(Value.Get(context));
    }
}
