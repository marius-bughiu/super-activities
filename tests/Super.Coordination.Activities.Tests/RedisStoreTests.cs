using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class RedisStoreTests : IDisposable
{
    private static readonly LeaseRequest Lock = new(ResourceKey.Create("lock", "ledger"), 1, TimeSpan.FromSeconds(30));
    private readonly FakeRedis _server = new();

    public void Dispose() => _server.Dispose();

    // For tests in which no answer or connection comes. The client then waits for the whole time.
    private const string Impatient = ",connectTimeout=2000,asyncTimeout=1000";

    private async Task<RedisStore> Open(string more = "")
    {
        var store = new RedisStore(_server.Connection + more);
        await store.ConnectAsync(default);
        await store.ConnectAsync(default);
        return store;
    }

    [Fact]
    public async Task HoldsRenewsAndReleasesALease()
    {
        await using var store = await Open();
        await using var other = await Open();
        var lease = await store.TryAcquireAsync(Lock, default);
        Assert.Equal((Lock.Duration, Lock.Duration / 3), (lease!.Validity, lease.Interval));
        Assert.True(await lease.RenewAsync(default));
        Assert.Null(await other.TryAcquireAsync(Lock, default));
        Assert.True(await lease.ReleaseAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
        Assert.False(await lease.RenewAsync(default));
        Assert.NotNull(await other.TryAcquireAsync(Lock, default));
    }

    [Fact]
    public async Task RecordsFollowTheContract()
    {
        await RecordContract.Check(() => new RedisStore(_server.Connection), Task.Delay, TimeSpan.FromMilliseconds(300));
        await RecordContract.CheckState(() => new RedisStore(_server.Connection), Task.Delay, slow: TimeSpan.FromSeconds(9));
        await using var store = await Open();
        _server.Error = "OOM command not allowed";
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.AskAsync(new(RecordOperation.Find, "key"), default));
        Assert.Equal("Redis rejected the request (OOM).", error.Message);
    }

    [Fact]
    public async Task ScopesInALoopReuseTheConnection()
    {
        for (var item = 0; item < 5; item++)
        {
            await using var store = await Open();
            await (await store.TryAcquireAsync(Lock, default))!.ReleaseAsync(default);
        }
        Assert.Equal(1, _server.Accepted);

        // Different settings can mean another user, and a connection in use belongs to its scope.
        await using var other = new RedisStore(_server.Connection + ",name=Invoices");
        await other.ConnectAsync(default);
        await using var first = await Open();
        Assert.Equal(2, _server.Accepted);
        await using var second = await Open();
        Assert.Equal(3, _server.Accepted);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("silent")]
    [InlineData("failed")]
    public async Task BrokenConnectionIsNotReused(string how)
    {
        await using (var store = await Open())
        {
            _server.Error = how == "failed" ? "NOPERM no permission" : null;
            if (how == "failed") await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
            _server.Error = null;
        }
        if (how == "closed") _server.Drop();
        if (how == "silent") _server.Forget();
        await using var next = await Open();
        // The library can also reconnect the closed one by itself.
        Assert.True(_server.Accepted > 1);
        Assert.NotNull(await next.TryAcquireAsync(Lock, default));
    }

    [Fact]
    public async Task UnusedConnectionsAreFewAndCloseSoon()
    {
        var idle = new IdleRedisConnections(TimeSpan.FromMilliseconds(500), capacity: 1);
        foreach (var name in new[] { "first", "second" })
        {
            await using var store = new RedisStore($"{_server.Connection},name={name}", idle);
            await store.ConnectAsync(default);
        }
        Assert.Null(idle.Take($"{_server.Connection},name=first"));
        await ManualClock.Eventually(() => _server.Connected == 0);
        Assert.Null(idle.Take($"{_server.Connection},name=second"));
    }

    [Fact]
    public async Task ExpiredLeaseIsGone()
    {
        await using var store = await Open();
        var lease = await store.TryAcquireAsync(Lock with { Duration = TimeSpan.FromMilliseconds(100) }, default);
        await Task.Delay(150);
        Assert.False(await lease!.RenewAsync(default));
        Assert.NotNull(await store.TryAcquireAsync(Lock, default));
    }

    [Fact]
    public async Task DoesNotRevealTheMachineName()
    {
        await using (await Open())
        await using (var named = new RedisStore(_server.Connection + ",name=Invoices")) await named.ConnectAsync(default);
        Assert.Equal(["Invoices", "Super.Coordination.Activities"], _server.ClientNames.Distinct().Order());
    }

    [Theory]
    [InlineData("NOPERM this user has no permissions to run the 'time' command", "Redis rejected the request (NOPERM).")]
    [InlineData("READONLY You can't write against a read only replica.", "Redis rejected the request (READONLY).")]
    [InlineData("unexpected text about user robot", "The Redis request failed (RedisServerException).")]
    public async Task ServerErrorKeepsOnlyItsCode(string reply, string expected)
    {
        await using var store = await Open();
        _server.Error = reply;
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal(expected, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task UnreachableServerAndWrongPasswordAreReportedWithoutTheEndpoint()
    {
        _server.RejectPassword = true;
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => Open(Impatient));
        Assert.Equal("Cannot connect to Redis (AuthenticationFailure).", error.Message);
        _server.Dispose();
        error = await Assert.ThrowsAsync<CoordinationStoreException>(() => Open(Impatient));
        Assert.Equal("Cannot connect to Redis (UnableToConnect).", error.Message);
        Assert.DoesNotContain("not-a-real-secret", error.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("password=secret")]
    [InlineData("unknown=secret,127.0.0.1:6379")]
    public void InvalidConnectionStringIsNotRepeatedInTheError(string connection)
    {
        var error = Assert.Throws<CoordinationStoreException>(() => new RedisStore(connection));
        Assert.Equal("The Redis connection string is not valid.", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task SilentServerIsAnOutageAndItsLateGrantIsReleased()
    {
        await using var other = await Open();
        Assert.NotNull(await other.TryAcquireAsync(Lock with { Key = "other" }, default));
        await using var store = await Open(Impatient);
        _server.Silent = true;
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("Redis did not answer in time.", error.Message);
        // The server had granted the permit. Only the other key still has a holder.
        await ManualClock.Eventually(() => _server.Holders == 1);
    }

    [Fact]
    public async Task CancellationStopsAWaitForTheServer()
    {
        var store = await Open(",asyncTimeout=5000");
        _server.Silent = true;
        using var cancel = new CancellationTokenSource();
        var waiting = store.TryAcquireAsync(Lock, cancel.Token);
        // A fixed time could end after the client's own limit on a busy build machine.
        await ManualClock.Eventually(() => _server.Scripts == 1);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        // The server had granted the permit. Closing does not stop the release that was sent after it.
        await store.DisposeAsync();
        await ManualClock.Eventually(() => _server.Scripts == 2 && _server.Holders == 0);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await using var late = new RedisStore(_server.Connection);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => late.ConnectAsync(canceled.Token));
    }

    [Fact]
    public void RequestThatTheClientCancelsByItselfIsAnOutage()
    {
        // The client does this when the connection breaks while it writes a request.
        var error = Assert.IsType<CoordinationStoreException>(RedisStore.Failure(new TaskCanceledException(), default));
        Assert.Equal("The connection to Redis ended.", error.Message);
        Assert.IsType<OperationCanceledException>(RedisStore.Failure(new TimeoutException(), new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task LeaseSurvivesABrokenConnection()
    {
        await using var store = await Open();
        var lease = await store.TryAcquireAsync(Lock, default);
        _server.Drop();
        // The client connects again by itself. Requests fail at once until then.
        for (var end = Environment.TickCount64 + 20_000; ; await Task.Delay(100))
        {
            try
            {
                Assert.True(await lease!.RenewAsync(default));
                return;
            }
            catch (CoordinationStoreException) when (Environment.TickCount64 < end) { }
        }
    }

    [Fact]
    public async Task SessionNoticesALeaseThatTheServerForgot()
    {
        // Only the test moves the time, so a busy build machine cannot end the lease.
        var clock = new ManualClock();
        var session = new LeaseSession(() => new RedisStore(_server.Connection), Lock, clock);
        Assert.True(await session.AcquireAsync(TimeSpan.Zero, default));
        for (var renewals = 1; renewals <= 2; renewals++)
        {
            await clock.Advance(10);
            await ManualClock.Eventually(() => _server.Scripts == 1 + renewals);
        }
        Assert.True(session.IsHeld);
        _server.Clear();
        await clock.Advance(10);
        await session.Lost.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(4, _server.Scripts);
        Assert.False((await session.EndAsync()).Held);
    }
}
