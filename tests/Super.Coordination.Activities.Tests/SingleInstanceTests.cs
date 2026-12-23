using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

public sealed class SingleInstanceTests
{
    private readonly TestServer _server = new();
    private readonly Robot _robot = Robot.Create();

    private Job Run(Activity workflow, Robot? robot = null) => new Job(workflow, _server, (robot ?? _robot).Runtime).Start();

    private static EnsureSingleInstance Guard(InstanceConflict mode, Action body, double wait = 0) =>
        Ready(new EnsureSingleInstance { WhenRunning = mode, Body = Body(Step(body)) }, wait);

    [Fact]
    public async Task SecondJobSkipsTheBodyLogsOneLineAndSucceeds()
    {
        var first = await _server.Hold("instance", "Invoices");
        var ran = false;
        var outputs = await Run(Guard(InstanceConflict.Exit, () => ran = true, wait: 300)).Succeeds();
        Assert.False(ran);
        Assert.False((bool)outputs["Entered"]);
        var line = Assert.Single(_robot.Lines);
        Assert.Equal(TraceEventType.Information, line.EventType);
        Assert.Equal("[Super.Coordination.Activities] Ensure Single Instance skipped its body, because another job holds instance " +
            ResourceKey.Short(ResourceKey.Create("instance", "Invoices")) + ".", line.Message);

        await first.CloseAsync();
        outputs = await Run(Guard(InstanceConflict.Exit, () => ran = true)).Succeeds();
        Assert.True(ran);
        Assert.True((bool)outputs["Entered"]);
        Assert.Single(_robot.Lines);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task StepsAfterASkippedBodyStillRun()
    {
        await _server.Hold("instance", "Invoices");
        var after = false;
        await Run(new Sequence
        {
            Activities = { Guard(InstanceConflict.Exit, () => Assert.Fail("Second instance.")), Step(() => after = true) }
        }).Succeeds();
        Assert.True(after);
    }

    [Fact]
    public async Task WaitModeRunsAfterTheOtherJob()
    {
        var first = await _server.Hold("instance", "Invoices");
        var ran = false;
        var second = Run(Guard(InstanceConflict.Wait, () => ran = true, wait: 25));
        await ManualClock.Eventually(() => _server.Attempts > 2);
        Assert.False(ran);
        await first.CloseAsync();
        await second.Succeeds();
        Assert.True(ran);
    }

    [Theory]
    [InlineData(InstanceConflict.Fail, 300)]
    [InlineData(InstanceConflict.Wait, 0.2)]
    public async Task ThrowsWhenTheOtherJobKeepsRunning(InstanceConflict mode, double wait)
    {
        await _server.Hold("instance", "Invoices");
        await Run(Guard(mode, () => Assert.Fail("Second instance."), wait)).Fails<LockNotAcquiredException>();
    }

    [Fact]
    public async Task InstanceKeyReplacesTheProcessName()
    {
        await _server.Hold("instance", "Invoices");
        var ran = false;
        var guard = Guard(InstanceConflict.Fail, () => ran = true);
        guard.InstanceKey = "Invoices for tenant A";
        await Run(guard).Succeeds();
        Assert.True(ran);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingProcessNameNeedsAKey(bool broken)
    {
        var robot = Robot.Create();
        robot.ProcessName = null;
        robot.Broken = broken;
        var error = await Run(Guard(InstanceConflict.Exit, () => { }), robot).Fails<InvalidOperationException>();
        Assert.Contains("Set Instance Key", error.Message);
        var guard = Guard(InstanceConflict.Exit, () => { });
        guard.InstanceKey = "Invoices";
        await Run(guard, robot).Succeeds();
    }

    [Fact]
    public async Task UnknownModeIsRejected() =>
        await Run(Guard((InstanceConflict)9, () => { })).Fails<ArgumentOutOfRangeException>();
}
