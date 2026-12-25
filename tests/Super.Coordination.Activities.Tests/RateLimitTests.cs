using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

public sealed class RateLimitTests
{
    private readonly ManualClock _clock = new();
    private readonly TestServer _server;
    private readonly Robot _robot = Robot.Create();

    public RateLimitTests() => _server = new(_clock);

    private Job Start(Activity workflow) => new Job(workflow, _server, _robot.Runtime).Start();

    // Bodies that start one after the other in one job.
    private static Sequence Repeat(int times, Func<Activity> step)
    {
        var sequence = new Sequence();
        for (var time = 0; time < times; time++) sequence.Activities.Add(step());
        return sequence;
    }

    [Fact]
    public async Task ThreeRobotsStartAtMostSixtyBodiesInFiveMinutes()
    {
        using var redis = new FakeRedis { Records = new(_clock) };
        var starts = new List<(int Robot, TimeSpan Time)>();
        var jobs = Enumerable.Range(0, 3).Select(robot =>
        {
            var scope = Limit(Step(() =>
            {
                lock (starts) starts.Add((robot, _clock.Now));
            }));
            scope.Provider = CoordinationProvider.Redis;
            return new Job(new While(true) { Body = scope }, new RedisServices(redis, _clock)).Start();
        }).ToList();

        var begin = _clock.Now;
        await _clock.Advance(300, timers: 3);
        await _clock.Parked(3);
        // Ten permits at once and then one every six seconds.
        Assert.Equal(60, starts.Count);
        Assert.Equal(10, starts.Count(start => start.Time == begin));
        Assert.Equal(Enumerable.Range(1, 50).Select(permit => begin + permit * TimeSpan.FromSeconds(6)), starts.Skip(10).Select(start => start.Time));
        // The robots take turns. None of them has to compete for a permit that another one wants too.
        Assert.All(starts.Skip(10).Chunk(3).Where(turn => turn.Length == 3), turn => Assert.Equal(3, turn.Select(start => start.Robot).Distinct().Count()));
        // One request per permit, also for the three that wait now. Nobody polls.
        Assert.Equal(63, redis.Scripts);
        jobs.ForEach(job => job.App.Cancel(Job.Limit));
        foreach (var job in jobs) await job.IsCanceled();
    }

    [Fact]
    public async Task BurstOfOneSpacesTheStarts()
    {
        var starts = new List<double>();
        var begin = _clock.Now;
        var job = Start(Repeat(3, () =>
        {
            var scope = Limit(Step(() => starts.Add((_clock.Now - begin).TotalSeconds)), permits: 6);
            scope.Burst = 1;
            return scope;
        }));
        await _clock.Advance(20);
        await job.Succeeds();
        Assert.Equal([0, 10, 20], starts);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task SavedPermitsComeBackOneByOne()
    {
        var scope = () => Limit(Step(() => { }), permits: 2, wait: 0);
        await Start(Repeat(2, scope)).Succeeds();
        var error = await Start(scope()).Fails<RateLimitExceededException>();
        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
        // The refused request took nothing.
        _clock.Sleep(29);
        Assert.Equal(TimeSpan.FromSeconds(1), (await Start(scope()).Fails<RateLimitExceededException>()).RetryAfter);
        _clock.Sleep(1);
        await Start(scope()).Succeeds();
        await Start(scope()).Fails<RateLimitExceededException>();
    }

    [Fact]
    public async Task FailsAtOnceWhenNoPermitBecomesFreeInTime()
    {
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        var ran = false;
        var error = await Start(Limit(Step(() => ran = true), permits: 1, wait: 59)).Fails<RateLimitExceededException>();
        Assert.False(ran);
        Assert.Equal(TimeSpan.FromMinutes(1), error.RetryAfter);
        Assert.Equal($"'Rate Limit Scope' got no permit of limit {ResourceKey.Short(ResourceKey.Create("limit", "invoices/api"))} " +
            "within 59 s. The next one is free in 60 s.", error.Message);
        Assert.Equal(0, _clock.Started);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task CanceledWaitEndsAtOnceAndKeepsItsPermit()
    {
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        var ran = false;
        var job = Start(Limit(Step(() => ran = true), permits: 1));
        await _clock.Parked();
        Assert.True(_server.AllClosed);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
        Assert.False(ran);
        // Another job could already wait behind the canceled one, so its place stays empty.
        Assert.Equal(TimeSpan.FromMinutes(2), (await Start(Limit(Step(() => { }), permits: 1, wait: 0)).Fails<RateLimitExceededException>()).RetryAfter);
        Assert.Contains("waits 60 s for limit", Assert.Single(_robot.Texts(TraceEventType.Information)));
    }

    [Fact]
    public async Task FailedBodyKeepsItsPermit()
    {
        await Start(Limit(Step(() => throw new TimeoutException("Dependency")), permits: 1)).Fails<TimeoutException>();
        await Start(Limit(Step(() => { }), permits: 1, wait: 0)).Fails<RateLimitExceededException>();
    }

    [Fact]
    public async Task BodyDoesNotRunWithoutTheServer()
    {
        var ran = false;
        _server.Connecting = _ => throw new CoordinationStoreException("Redis did not answer.");
        await Start(Limit(Step(() => ran = true))).Fails<CoordinationStoreException>();
        Assert.False(ran);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task CancellationDoesNotWaitForAServerThatHangs()
    {
        var asked = new TaskCompletionSource();
        _server.Asking = _ =>
        {
            asked.SetResult();
            return Task.Delay(Timeout.Infinite);
        };
        var job = Start(Limit(Step(() => { })));
        await asked.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
    }

    [Fact]
    public async Task LimitsOfOneJobNeedNoServer()
    {
        RateLimitScope Scope()
        {
            var scope = Limit(Step(() => { }), permits: 1, wait: 0);
            (scope.SharedBy, scope.ConnectionString) = (StateSharing.ThisJob, new());
            return scope;
        }
        await Start(Repeat(2, Scope)).Fails<RateLimitExceededException>();
        Assert.Empty(_server.Opened);
        // The next job in the same process starts with its own permits.
        _robot.JobId = Guid.NewGuid();
        await Start(Scope()).Succeeds();
        await Start(Limit(Step(() => { }), permits: 1, wait: 0)).Succeeds();
    }

    [Fact]
    public async Task ScopeInsideAnotherOneForTheSameLimitIsAMistake()
    {
        var error = await Start(Limit(Limit(Step(() => { })))).Fails<InvalidOperationException>();
        Assert.Contains("is inside another scope for limit", error.Message);
        await Start(Limit(Limit(Step(() => { }), resource: "other"))).Succeeds();
        // A circuit with the same name is something else.
        await Start(Circuit(Limit(Step(() => { })))).Succeeds();
    }

    public static TheoryData<string, Action<RateLimitScope>> Mistakes => new()
    {
        { "resource name", scope => scope.Resource = " " },
        { "connection string", scope => scope.ConnectionString = new InArgument<System.Security.SecureString>(_ => Secret("")) },
        { "100000 permits", scope => scope.Permits = 0 },
        { "1000 permits per second", scope => (scope.Permits, scope.Interval) = (1001, TimeSpan.FromSeconds(1)) },
        { "interval", scope => scope.Interval = TimeSpan.FromMilliseconds(999) },
        { "burst", scope => scope.Burst = 11 },
        { "one day", scope => scope.WaitTimeout = TimeSpan.FromDays(2) }
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public async Task InvalidSettingsFailBeforeTheServerIsAsked(string message, Action<RateLimitScope> mistake)
    {
        var scope = Limit(Step(() => { }));
        mistake(scope);
        var end = await Start(scope).Completed;
        Assert.Contains(message, Assert.IsAssignableFrom<ArgumentException>(end.TerminationException).Message);
        Assert.Empty(_server.Opened);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(100_000, 86_400)]
    [InlineData(7, 60)]
    public async Task SpacingNeverAllowsMoreThanTheLimit(int permits, int interval)
    {
        var spacing = TimeSpan.Zero;
        _server.Asking = request =>
        {
            spacing = request.Time;
            return Task.CompletedTask;
        };
        var scope = Limit(Step(() => { }), permits);
        scope.Interval = TimeSpan.FromSeconds(interval);
        await Start(scope).Succeeds();
        Assert.True(spacing * permits >= TimeSpan.FromSeconds(interval));
        Assert.Equal(0, spacing.Ticks % TimeSpan.TicksPerMillisecond);
    }
}
