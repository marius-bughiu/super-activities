using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

/// <summary>A lost lease stops the body and never ends as a success.</summary>
public sealed class LeaseLossTests
{
    private readonly TestServer _server = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly Robot _robot = Robot.Create();

    private Job Run(Activity workflow) => new Job(workflow, _server, _robot.Runtime).Start();

    private void AssertReported()
    {
        var line = Assert.Single(_robot.Texts(TraceEventType.Warning));
        Assert.StartsWith("[Super.Coordination.Activities] Lock Scope lost lock ", line);
        Assert.EndsWith("Another job may have entered.", line);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task StopsAnIdleBody()
    {
        var error = await Run(Lock(new Sequence
        {
            Activities = { Step(_server.Restart), new Delay { Duration = TimeSpan.FromMinutes(5) }, Step(() => Assert.Fail("Later step.")) }
        })).Fails<LeaseLostException>();
        Assert.StartsWith("'Lock Scope' lost lock ", error.Message);
        AssertReported();
    }

    [Fact]
    public async Task CancelsAsynchronousWorkAndRunsFinallyBlocks()
    {
        var canceled = false;
        var cleaned = false;
        await Run(Lock(new TryCatch
        {
            Try = Forever(_server.Restart, () => canceled = true),
            Finally = Step(() => cleaned = true)
        })).Fails<LeaseLostException>();
        Assert.True(canceled);
        Assert.True(cleaned);
        AssertReported();
    }

    [Fact]
    public async Task SynchronousBodyFinishesButStillFaults()
    {
        // Nothing can interrupt a blocking step. The scope must not report success after it.
        var steps = 0;
        Activity Block() => Step(() =>
        {
            if (steps++ == 0) _server.Restart();
            Thread.Sleep(50);
        });
        await Run(Lock(new Sequence { Activities = { Block(), Block(), Block(), Block() } })).Fails<LeaseLostException>();
        Assert.Equal(4, steps);
        AssertReported();
    }

    [Fact]
    public async Task LossNoticedOnlyByTheReleaseFaultsToo()
    {
        _server.Interval = TimeSpan.FromMinutes(1);
        await Run(Lock(Step(_server.Restart))).Fails<LeaseLostException>();
        AssertReported();
    }

    [Fact]
    public async Task ExceptionFromTheBodyWinsOverTheLoss()
    {
        var failure = new InvalidOperationException("Business failure.");
        var end = await Run(Lock(Step(() =>
        {
            _server.Restart();
            Thread.Sleep(100);
            throw failure;
        }))).Completed;
        Assert.Same(failure, end.TerminationException);
        AssertReported();
    }

    [Fact]
    public async Task OtherJobEntersOnlyAfterTheBodyWasStopped()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        bool running = false, entered = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = new Job(Lock(Forever(() =>
        {
            running = true;
            // Only this job cannot reach the server any more.
            server.Renewing = server.Releasing = _ => throw new CoordinationStoreException("Partitioned.");
            started.SetResult();
        }, () => running = false)), server).Start();
        await started.Task.WaitAsync(Job.Limit);
        var other = new Job(Lock(Async(_ =>
        {
            entered = true;
            return leave.Task;
        }), wait: 60), server).Start();

        await clock.Advance(26, timers: 2);
        Assert.True(running);
        await clock.Advance(1, timers: 2);
        await holder.Fails<LeaseLostException>();
        Assert.False(running);
        // The server keeps the lease of the first job for 30 seconds.
        await clock.Advance(2.9);
        Assert.False(entered);
        await clock.Advance(2.1);
        await ManualClock.Eventually(() => entered);
        leave.SetResult();
        await other.Succeeds();
    }

    [Fact]
    public async Task FailedReleaseOnlyWritesAWarning()
    {
        _server.Releasing = _ => throw new CoordinationStoreException("Redis did not answer in time.");
        await Run(Lock(Step(() => { }))).Succeeds();
        var line = Assert.Single(_robot.Texts(TraceEventType.Warning));
        Assert.Contains("Lock Scope could not confirm the release of lock ", line);
        Assert.Contains("Redis did not answer in time.", line);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task FailedReleaseDoesNotReplaceTheBodyException()
    {
        var failure = new InvalidOperationException("Business failure.");
        _server.Releasing = _ => throw new CoordinationStoreException("No answer.");
        var end = await Run(Lock(Step(() => throw failure))).Completed;
        Assert.Same(failure, end.TerminationException);
        Assert.Single(_robot.Texts(TraceEventType.Warning));
    }
}
