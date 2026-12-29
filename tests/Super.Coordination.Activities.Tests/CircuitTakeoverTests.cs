using System.Activities;
using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class CircuitTakeoverTests
{
    [Fact]
    public async Task CleanExitWithoutEntryFails()
    {
        // Zero rounds make Program exit successfully without running a workflow or opening a connection.
        using var child = Backend.Start(CoordinationProvider.SqlServer, "unused", holders: 1, rounds: 0, hold: 0, lease: 5);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => child.Enters());
        Assert.Contains("before body entry", error.Message);
        Assert.Empty(await child.Finishes());
    }

    [Fact]
    public async Task OtherOutputCannotStandInForAnEntry()
    {
        var output = new JobOutput();
        output.Read("test 12");
        output.Read("exit 12");
        output.Read("noise 13");
        output.Read("enter private");
        output.Read(null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => output.Enters());
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task OrdinaryJobsStillEnterWithoutATestMarker()
    {
        var output = new JobOutput();
        output.Read("enter 14");
        await output.Enters();
        output.Read("exit 15");
        Assert.Equal([(true, 14L), (false, 15L)], output.Events);
    }

    [Theory]
    [InlineData("test 10", true)]
    [InlineData("test 11", false)]
    [InlineData("", false)]
    public async Task TheFirstEntryMustMatchTheTestMarker(string marker, bool matches)
    {
        var output = new JobOutput();
        output.Read(marker);
        output.Read("enter 10");
        output.Read("test 10");
        output.Read(null);
        if (matches) await output.Enters(requireTest: true);
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => output.Enters(requireTest: true));
            Assert.Contains("without a matching half-open test marker", error.Message);
        }
    }

    [Fact]
    public async Task FailedReportLeavesNoTestForTheChild()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        var reports = 0;
        server.Asking = request =>
        {
            if (request.Operation != RecordOperation.Swap) return Task.CompletedTask;
            reports++;
            throw new CoordinationStoreException(Make.Connection);
        };
        await FailOnce(server);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Backend.WaitForHalfOpen(Read(server), clock).WaitAsync(Job.Limit));
        Assert.Equal(1, reports);
        Assert.Contains("Closed", error.Message);
        Assert.DoesNotContain(Make.Connection, error.ToString());
        Assert.DoesNotContain("invoices", error.ToString());
    }

    [Fact]
    public async Task StateReadFailureDoesNotExposeTheServerMessage()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock) { Asking = _ => throw new CoordinationStoreException(Make.Connection) };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Backend.WaitForHalfOpen(Read(server), clock).WaitAsync(Job.Limit));
        Assert.Contains(nameof(CoordinationStoreException), error.Message);
        Assert.DoesNotContain(Make.Connection, error.ToString());
    }

    [Fact]
    public async Task WaitsForTheBreakWithoutTakingTheTest()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        await FailOnce(server);
        var get = Read(server);
        var ready = Backend.WaitForHalfOpen(get, clock);
        await clock.Advance(1);
        Assert.False(ready.IsCompleted);
        await clock.Advance(1);
        await ready.WaitAsync(Job.Limit);
        Assert.Equal((CircuitState.HalfOpen, TimeSpan.Zero), Backend.ReadCircuit(get, Job.Limit));
    }

    [Fact]
    public async Task SetupDoesNotWaitOutAnotherTester()
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        await FailOnce(server);
        clock.Sleep(2);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tester = new Job(Make.Circuit(Make.Forever(entered.SetResult)), server).Start();
        try
        {
            await entered.Task.WaitAsync(Job.Limit);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Backend.WaitForHalfOpen(Read(server), clock).WaitAsync(Job.Limit));
            Assert.Contains("another half-open tester", error.Message);
        }
        finally
        {
            tester.App.Cancel(Job.Limit);
            await tester.IsCanceled();
        }
    }

    [Fact]
    public async Task SetupCapsReadsWhenTheServerClockStops()
    {
        var server = new TestServer(new ManualClock());
        await FailOnce(server);
        var reads = 0;
        server.Asking = request =>
        {
            Assert.Equal(RecordOperation.Read, request.Operation);
            reads++;
            return Task.CompletedTask;
        };
        var clock = new ManualClock();
        var ready = Backend.WaitForHalfOpen(Read(server), clock);
        await clock.Advance(8);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => ready.WaitAsync(Job.Limit));
        Assert.Contains("Open", error.Message);
        Assert.Equal(5, reads);
    }

    private static async Task FailOnce(TestServer server)
    {
        var scope = Make.Circuit(Make.Step(() => throw new DependencyException()), threshold: 1);
        scope.BreakDuration = TimeSpan.FromSeconds(2);
        await new Job(scope, server).Start().Fails<DependencyException>();
    }

    private static WorkflowInvoker Read(TestServer server)
    {
        var get = new WorkflowInvoker(new GetCircuitState { Resource = "invoices/api", ConnectionString = Make.Connected });
        get.Extensions.Add<CoordinationServices>(() => new TestServices(server));
        return get;
    }
}
