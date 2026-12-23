using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Security;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;

namespace Super.Coordination.Activities.Tests;

public sealed class ScopeTests
{
    private readonly TestServer _server = new();
    private readonly Robot _robot = Robot.Create();

    private Job Run(Activity workflow) => new Job(workflow, _server, _robot.Runtime).Start();

    public static TheoryData<CoordinationScope> Scopes => new()
    {
        new LockScope { Resource = "ledger" },
        new SemaphoreScope { Resource = "ledger" },
        new EnsureSingleInstance()
    };

    [Theory]
    [MemberData(nameof(Scopes))]
    public async Task HoldsThePermitOnlyWhileTheBodyRuns(CoordinationScope scope)
    {
        var inside = 0;
        scope.Body = Body(Step(() => inside = _server.Holders));
        await Run(Ready(scope)).Succeeds();
        Assert.Equal(1, inside);
        Assert.Equal(0, _server.Holders);
        Assert.True(_server.AllClosed);
        Assert.Equal((CoordinationProvider.SqlServer, Connection), Assert.Single(_server.Opened));
        Assert.Empty(_robot.Lines);
    }

    [Fact]
    public async Task PassesProviderNameLimitAndDurationToTheServer()
    {
        var scope = Ready(new SemaphoreScope { Resource = "ledger", MaxHolders = 7, Body = Body() });
        scope.Provider = CoordinationProvider.Redis;
        scope.LeaseDuration = TimeSpan.FromSeconds(45);
        await Run(scope).Succeeds();
        Assert.Equal(CoordinationProvider.Redis, Assert.Single(_server.Opened).Provider);
        Assert.Equal(new LeaseRequest(ResourceKey.Create("semaphore", "ledger"), 7, TimeSpan.FromSeconds(45)),
            Assert.Single(_server.Requests));
    }

    [Fact]
    public async Task EachProviderHasItsOwnStore()
    {
        var services = new CoordinationServices();
        await using var sql = services.Open(CoordinationProvider.SqlServer, "Server=db.example.test;Database=Locks");
        await using var postgres = services.Open(CoordinationProvider.PostgreSql, "Host=db.example.test;Database=Locks");
        await using var redis = services.Open(CoordinationProvider.Redis, "cache.example.test");
        await using var blob = services.Open(CoordinationProvider.AzureBlob, "https://account.blob.example.test/locks?sig=secret");
        Assert.IsType<SqlStore>(sql);
        Assert.IsType<PostgresStore>(postgres);
        Assert.IsType<RedisStore>(redis);
        Assert.IsType<BlobStore>(blob);
        Assert.Throws<ArgumentOutOfRangeException>(() => services.Open((CoordinationProvider)9, "Server=db.example.test;Database=Locks"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CompetingJobsNeverExceedTheLimit(int limit)
    {
        int inside = 0, most = 0, entered = 0;
        var gate = new object();
        // Every job waits inside until the scope is full once, so the test also proves that the limit is reached.
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Activity Work() => Async(async cancellation =>
        {
            lock (gate)
            {
                entered++;
                most = Math.Max(most, ++inside);
                if (inside == limit) full.TrySetResult();
            }
            await full.Task.WaitAsync(cancellation);
            await Task.Delay(20, cancellation);
            lock (gate) inside--;
        });
        CoordinationScope Scope() => limit == 1 ? Lock(Work(), wait: 25)
            : Ready(new SemaphoreScope { Resource = "ledger", MaxHolders = limit, Body = Body(Work()) }, wait: 25);
        var jobs = Enumerable.Range(0, 8).Select(_ => Run(Scope())).ToList();
        foreach (var job in jobs) await job.Succeeds();
        Assert.Equal(8, entered);
        Assert.Equal(limit, most);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task DifferentResourcesAndPrimitivesDoNotCompete()
    {
        await using var held = new Held(await _server.Hold("lock", "ledger"));
        await Run(Lock(Step(() => { }), resource: "Ledger")).Succeeds();
        await Run(Ready(new SemaphoreScope { Resource = "ledger", MaxHolders = 1, Body = Body() })).Succeeds();
        await Run(Ready(new EnsureSingleInstance { InstanceKey = "ledger", WhenRunning = InstanceConflict.Fail, Body = Body() })).Succeeds();
        await Run(Lock(Step(() => { }))).Fails<LockNotAcquiredException>();
    }

    [Fact]
    public async Task RunsAgainInALoop()
    {
        var count = new Variable<int>("count");
        var bodies = 0;
        await Run(new Sequence
        {
            Variables = { count },
            Activities =
            {
                new While(context => count.Get(context) < 3)
                {
                    Body = new Sequence
                    {
                        Activities =
                        {
                            Lock(Step(() => bodies++)),
                            new Assign<int> { To = count, Value = new InArgument<int>(context => count.Get(context) + 1) }
                        }
                    }
                }
            }
        }).Succeeds();
        Assert.Equal(3, bodies);
        Assert.Equal(3, _server.Releases);
    }

    [Fact]
    public void RunsUnderAWorkflowInvoker()
    {
        var ran = false;
        var invoker = new WorkflowInvoker(Lock(Step(() => ran = true)));
        invoker.Extensions.Add<CoordinationServices>(() => new TestServices(_server));
        invoker.Invoke();
        Assert.True(ran);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task ThrowsAfterTheWaitWithoutRunningTheBody()
    {
        await using var held = new Held(await _server.Hold("lock", "ledger"));
        var ran = false;
        var error = await Run(Lock(Step(() => ran = true), wait: 0.3)).Fails<LockNotAcquiredException>();
        Assert.False(ran);
        // A busy build machine can take longer than the wait.
        Assert.Matches($@"^'Lock Scope' did not get lock {ResourceKey.Short(ResourceKey.Create("lock", "ledger"))} within \d+(\.\d)? s, because other jobs kept it\.$",
            error.Message);
        Assert.Equal(1, _server.Holders);
        Assert.Equal(0, _server.Releases);
    }

    [Fact]
    public async Task UnreachableServerIsNotReportedAsABusyLock()
    {
        _server.Connecting = _ => throw new CoordinationStoreException("Cannot connect.");
        var error = await Run(Lock(Step(() => Assert.Fail("No lock.")), wait: 300)).Fails<CoordinationStoreException>();
        Assert.Equal("Cannot connect.", error.Message);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task ReleasesAfterABodyFaultAndKeepsTheOriginalException()
    {
        var failure = new InvalidOperationException("Business failure.");
        var held = -1;
        var branchStopped = false;
        _server.Releasing = _ =>
        {
            // The other branch must be over before another job can enter.
            Assert.True(branchStopped);
            held = _server.Holders;
            return Task.CompletedTask;
        };
        Exception? caught = null;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var parallel = new System.Activities.Statements.Parallel
        {
            Branches =
            {
                Forever(started.SetResult, () => branchStopped = true),
                new Sequence { Activities = { Async(_ => started.Task), Step(() => throw failure), Step(() => Assert.Fail("Later step.")) } }
            }
        };
        var fault = new DelegateInArgument<InvalidOperationException>();
        await Run(new TryCatch
        {
            Try = Lock(parallel),
            Catches =
            {
                new Catch<InvalidOperationException>
                {
                    Action = new ActivityAction<InvalidOperationException>
                    {
                        Argument = fault,
                        Handler = new Capture { Value = fault, Set = value => caught = value }
                    }
                }
            }
        }).Succeeds();
        Assert.Same(failure, caught);
        Assert.Contains(nameof(ReleasesAfterABodyFaultAndKeepsTheOriginalException), caught!.StackTrace);
        Assert.Equal(1, held);
        Assert.Equal(0, _server.Holders);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task CancelingTheJobStopsTheBodyThenReleases()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        _server.Releasing = _ =>
        {
            Assert.True(stopped);
            return Task.CompletedTask;
        };
        var job = Run(Lock(Forever(started.SetResult, () => stopped = true)));
        await started.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
        Assert.Equal(1, _server.Releases);
        Assert.Equal(0, _server.Holders);
        Assert.True(_server.AllClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelingAWaitEndsItAtOnce(bool hangingDriver)
    {
        var clock = new ManualClock();
        var server = new TestServer(clock);
        await using var held = new Held(await server.Hold("lock", "ledger"));
        var answer = new TaskCompletionSource();
        if (hangingDriver) server.Acquiring = _ => answer.Task;
        var job = new Job(Lock(Step(() => Assert.Fail("No lock.")), wait: 300), server).Start();
        await ManualClock.Eventually(() => server.Attempts > 1);
        // One timer renews the lock of the other job. The second one is the pause of this job.
        if (!hangingDriver) await clock.Parked(2);
        job.App.Cancel(Job.Limit);
        // The Robot allows about three seconds. Here the second timer limits the wait for the driver.
        if (hangingDriver) await clock.Advance(2, timers: 2);
        await job.IsCanceled();
        answer.SetResult();
        await held.DisposeAsync();
        await ManualClock.Eventually(() => server.AllClosed);
    }

    [Fact]
    public async Task CancelDuringTheReleaseWaitsForItsEnd()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Releasing = _ => answer.Task;
        var job = Run(Lock(Step(() => { })));
        await ManualClock.Eventually(() => _server.Releases == 1);
        job.App.Cancel(Job.Limit);
        await Task.Delay(50);
        Assert.False(job.Completed.IsCompleted);
        answer.SetResult();
        await job.IsCanceled();
        Assert.Equal(0, _server.Holders);
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("terminate")]
    [InlineData("cancel failure")]
    public async Task ReleasesInTheBackgroundWhenTheHostEndsTheWorkflow(string how)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Activity step = how == "cancel failure" ? new ThrowsWhenCanceled(started) : Forever(started.SetResult);
        var job = Run(Lock(step));
        await started.Task.WaitAsync(Job.Limit);
        Assert.Equal(1, _server.Holders);
        if (how == "abort") job.App.Abort("Test");
        else if (how == "terminate") job.App.Terminate("Test", Job.Limit);
        else job.App.Cancel(Job.Limit);
        await ManualClock.Eventually(() => _server.Holders == 0 && _server.AllClosed);
    }

    [Theory]
    [InlineData("Resource")]
    [InlineData("ConnectionString")]
    [InlineData("WaitTimeout")]
    [InlineData("Provider")]
    public async Task RejectsInvalidInputsBeforeContactingTheServer(string input)
    {
        var scope = Lock(Step(() => Assert.Fail("Invalid.")));
        switch (input)
        {
            case "Resource": scope.Resource = " "; break;
            // The asset has no password.
            case "ConnectionString": scope.ConnectionString = new InArgument<SecureString>(_ => null!); break;
            case "WaitTimeout": scope.WaitTimeout = TimeSpan.FromSeconds(-1); break;
            default: scope.Provider = (CoordinationProvider)9; break;
        }
        var end = await Run(scope).Completed;
        Assert.IsAssignableFrom<ArgumentException>(end.TerminationException);
        Assert.Empty(_server.Opened);
    }

    [Theory]
    [InlineData(CoordinationProvider.Redis, 4.9, "5 to 3600")]
    [InlineData(CoordinationProvider.PostgreSql, 4.9, "5 to 3600")]
    [InlineData(CoordinationProvider.Redis, 3600.1, "5 to 3600")]
    [InlineData(CoordinationProvider.AzureBlob, 14.9, "15 to 60")]
    [InlineData(CoordinationProvider.AzureBlob, 60.1, "15 to 60")]
    public async Task RejectsALeaseThatTheServerCannotKeep(CoordinationProvider provider, double seconds, string limits)
    {
        var scope = Lock(Step(() => Assert.Fail("Invalid.")));
        (scope.Provider, scope.LeaseDuration) = (provider, TimeSpan.FromSeconds(seconds));
        Assert.Contains($"Use {limits} seconds", (await Run(scope).Fails<ArgumentOutOfRangeException>()).Message);
        Assert.Empty(_server.Opened);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(7200)]
    public async Task SqlServerIgnoresTheLeaseDuration(int seconds)
    {
        var scope = Lock(Step(() => { }));
        scope.LeaseDuration = TimeSpan.FromSeconds(seconds);
        await Run(scope).Succeeds();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task RejectsAnUnusableNumberOfHolders(int holders)
    {
        var scope = Ready(new SemaphoreScope { Resource = "ledger", MaxHolders = holders, Body = Body() });
        Assert.Contains("1 to 100", (await Run(scope).Fails<ArgumentOutOfRangeException>()).Message);
        Assert.Empty(_server.Opened);
    }

    private static readonly Variable<LockHandle?> Handle = new("handle");

    public static TheoryData<string, Activity> Unbound => new()
    {
        { "Resource", Ready(new LockScope { Body = Body() }) },
        { "Resource", Ready(new SemaphoreScope { Body = Body() }) },
        { "Resource", Ready(new AcquireLock { Handle = Handle }) },
        { "ConnectionString", new LockScope { Resource = "ledger", Body = Body() } },
        { "ConnectionString", new SemaphoreScope { Resource = "ledger", Body = Body() } },
        { "ConnectionString", new EnsureSingleInstance { Body = Body() } },
        { "Key", Ready(new RunOnce { Body = Body() }) },
        { "ConnectionString", new RunOnce { Key = "INV-1/post", Body = Body() } },
        { "Key", new WasStepDone { ConnectionString = Connected } },
        { "ConnectionString", new MarkStepDone { Key = "INV-1/post" } },
        { "ConnectionString", new AcquireLock { Resource = "ledger", Handle = Handle } },
        { "Handle", Ready(new AcquireLock { Resource = "ledger" }) },
        { "Handle", new ReleaseLock() }
    };

    [Theory]
    [MemberData(nameof(Unbound))]
    public void MissingInputIsAValidationError(string input, Activity activity)
    {
        var results = ActivityValidationServices.Validate(new Sequence { Variables = { Handle }, Activities = { activity } });
        Assert.Contains($"'{input}'", Assert.Single(results.Errors).Message);
    }

    [Fact]
    public void RequiresABody()
    {
        var error = Assert.Throws<InvalidWorkflowException>(() => Run(Ready(new LockScope { Resource = "ledger" })));
        Assert.Contains("'Lock Scope' requires a Body.", error.Message);
    }

    [Fact]
    public async Task NestedScopeOnTheSameResourceFailsInsteadOfWaitingForItself()
    {
        var error = await Run(Lock(Lock(Step(() => Assert.Fail("Nested.")), wait: 300))).Fails<InvalidOperationException>();
        Assert.Contains("would wait for its own job", error.Message);
        Assert.Equal(1, _server.Attempts);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task NestedScopesMayTakeDifferentResources()
    {
        var held = 0;
        await Run(Lock(Lock(Step(() => held = _server.Holders), resource: "archive"))).Succeeds();
        Assert.Equal(2, held);

        // The same name on another provider is another lock. Both providers share the memory server here.
        var elsewhere = Lock(Step(() => { }));
        elsewhere.Provider = CoordinationProvider.Redis;
        await Run(Lock(elsewhere)).Fails<LockNotAcquiredException>();
        Assert.True(_server.AllClosed);
    }

    private sealed class Held(LeaseSession session) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await session.CloseAsync();
    }

    private sealed class Capture : CodeActivity
    {
        public InArgument<InvalidOperationException> Value { get; set; } = null!;
        public Action<Exception> Set = null!;
        protected override void Execute(CodeActivityContext context) => Set(Value.Get(context));
    }

    private sealed class ThrowsWhenCanceled(TaskCompletionSource started) : NativeActivity
    {
        protected override bool CanInduceIdle => true;

        protected override void Execute(NativeActivityContext context)
        {
            context.CreateBookmark();
            started.SetResult();
        }

        protected override void Cancel(NativeActivityContext context) => throw new InvalidOperationException("Cancel failed.");
    }
}
