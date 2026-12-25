using System.Data.Common;
using System.Net.Sockets;
using Npgsql;
using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class PostgresStoreTests
{
    private const string Connection = "Host=db.example.test;Database=Locks;Username=robot;Password=not-a-real-secret";
    private readonly ManualClock _clock = new();
    private readonly FakeSql _server;

    public PostgresStoreTests() => _server = new(NpgsqlFactory.Instance) { Records = new(_clock) };

    private static LeaseRequest Request(string primitive, int permits) =>
        new(ResourceKey.Create(primitive, "ledger"), permits, TimeSpan.FromSeconds(30));

    private async Task<PostgresStore> Open()
    {
        var store = new PostgresStore(Connection, _server);
        await store.ConnectAsync(default);
        return store;
    }

    [Fact]
    public async Task RecordsFollowTheContract()
    {
        Task Pass(TimeSpan time)
        {
            _clock.Sleep(time.TotalSeconds);
            return Task.CompletedTask;
        }
        await RecordContract.Check(() => new PostgresStore(Connection, _server), Pass, TimeSpan.FromSeconds(5));
        await RecordContract.CheckState(() => new PostgresStore(Connection, _server), Pass, slow: TimeSpan.Zero);
        await RecordContract.CheckLimitRace(() => new PostgresStore(Connection, _server), Pass, jobs: 8, rounds: 10);
    }

    [Fact]
    public async Task LockIsARowThatExpires()
    {
        await using var first = await Open();
        await using var second = await Open();
        var request = Request("lock", 1);
        var lease = await first.TryAcquireAsync(request, default);
        Assert.Equal((request.Duration, request.Duration / 3), (lease!.Validity, lease.Interval));
        Assert.Equal([request.Key + ":0"], _server.Records.Keys);
        Assert.Null(await second.TryAcquireAsync(request, default));
        _clock.Sleep(20);
        // Another connection of a pool continues. An advisory lock would be lost.
        _server.Disconnect();
        Assert.True(await lease.RenewAsync(default));
        _clock.Sleep(20);
        Assert.Null(await second.TryAcquireAsync(request, default));
        _clock.Sleep(11);
        var next = await second.TryAcquireAsync(request, default);
        Assert.False(await lease.RenewAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
        Assert.True(await next!.ReleaseAsync(default));
        Assert.Empty(_server.Records.Keys);
    }

    [Fact]
    public async Task SemaphoreHasOneRowPerHolder()
    {
        var request = Request("semaphore", 2);
        for (var round = 0; round < 10; round++)
        {
            await using var store = await Open();
            var sent = 0;
            var first = await store.TryAcquireAsync(request, default, () => sent++);
            var second = await store.TryAcquireAsync(request, default, () => sent++);
            // The time of a lease counts from the request that can grant it, not from the search.
            Assert.Equal(2, sent);
            Assert.Null(await store.TryAcquireAsync(request, default));
            Assert.Equal([request.Key + ":0", request.Key + ":1"], _server.Records.Keys.Order());
            Assert.True(await first!.ReleaseAsync(default));
            Assert.True(await second!.ReleaseAsync(default));
        }
    }

    [Fact]
    public async Task FullSemaphoreNeedsOneRequestPerAttempt()
    {
        var request = Request("semaphore", 100);
        await using var store = await Open();
        for (var i = 0; i < 100; i++) Assert.NotNull(await store.TryAcquireAsync(request, default));
        var requests = 0;
        _server.Executing = _ =>
        {
            requests++;
            return Task.CompletedTask;
        };
        Assert.Null(await store.TryAcquireAsync(request, default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task JobThatLosesAFreeRowLooksAgain()
    {
        var request = Request("semaphore", 2);
        var lost = 0;
        for (var round = 0; round < 50; round++)
        {
            await using var store = await Open();
            var requests = 0;
            // Another job takes row 0 between the search and the claim.
            _server.Executing = _ =>
            {
                if (++requests == 2) _server.Records.Ask(new(RecordOperation.Claim, request.Key + ":0", "other", request.Duration));
                return Task.CompletedTask;
            };
            var lease = await store.TryAcquireAsync(request, default);
            if (requests == 4) lost++;
            Assert.Equal([request.Key + ":0", request.Key + ":1"], _server.Records.Keys.Order());
            _server.Executing = _ => Task.CompletedTask;
            Assert.True(await lease!.ReleaseAsync(default));
            Assert.Equal(request.Key + ":0", Assert.Single(_server.Records.Keys));
            _server.Records.Ask(new(RecordOperation.Release, request.Key + ":0", "other"));
        }
        Assert.InRange(lost, 1, 49);
    }

    [Fact]
    public async Task ClaimWithoutAnAnswerIsGivenBack()
    {
        await using var store = await Open();
        _server.Lost = 1;
        await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Request("lock", 1), default));
        Assert.Empty(_server.Records.Keys);
        Assert.NotNull(await store.TryAcquireAsync(Request("lock", 1), default));
    }

    [Theory]
    [InlineData(nameof(RecordOperation.Claim), 2)]
    [InlineData(nameof(RecordOperation.Mark), 2)]
    [InlineData(nameof(RecordOperation.Take), 2)]
    [InlineData(nameof(RecordOperation.Swap), 1)]
    [InlineData(nameof(RecordOperation.Renew), 1)]
    public async Task RowThatAppearsDuringTheStatementIsReadAgain(string operation, int statements)
    {
        await using var store = await Open();
        var asked = 0;
        _server.Hidden = () => ++asked == 1;
        await store.AskAsync(new(Enum.Parse<RecordOperation>(operation), "key", "a", TimeSpan.FromMinutes(1)), default);
        Assert.Equal(statements, asked);
    }

    [Fact]
    public async Task PermitIsAskedForAgainWhileOtherJobsTakeTheFreeOnes()
    {
        await using var store = await Open();
        var asked = 0;
        _server.Hidden = () => ++asked <= 5;
        var (state, outputs) = await store.AskAsync(new(RecordOperation.Take, "key", Time: TimeSpan.FromSeconds(6), Limit: TimeSpan.Zero), default);
        Assert.Equal((RecordState.Claimed, "6000", 6), (state, outputs, asked));
        // It does not go on forever.
        _server.Hidden = () => ++asked > 0;
        Assert.Equal(default, await store.AskAsync(new(RecordOperation.Take, "key", Time: TimeSpan.FromSeconds(6)), default));
        Assert.Equal(26, asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TimeOfAClaimCountsFromTheStatementThatMadeIt(bool step)
    {
        var asked = 0;
        // The first statement takes almost the whole lease and returns no row.
        _server.Hidden = () =>
        {
            if (++asked > 1) return false;
            _clock.Sleep(29);
            return true;
        };
        ICoordinationStore Open()
        {
            var store = new PostgresStore(Connection, _server);
            return step ? new StepClaims(store) : store;
        }
        var session = new LeaseSession(Open, Request(step ? "step" : "lock", 1), _clock);
        Assert.True(await session.AcquireAsync(TimeSpan.Zero, default));
        Assert.True(session.IsHeld);
        Assert.True(await session.CloseAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData(";Enlist=true;No Reset On Close=false")]
    public async Task ConnectionSettingsWorkWithAPoolerAndATransaction(string more)
    {
        await using (var store = new PostgresStore(Connection + more, _server)) await store.ConnectAsync(default);
        var settings = new NpgsqlConnectionStringBuilder(Assert.Single(_server.ConnectionStrings));
        Assert.False(settings.Enlist);
        Assert.True(settings.NoResetOnClose);
        Assert.Equal("Super.Coordination.Activities", settings.ApplicationName);
        Assert.Equal(("db.example.test", "Locks", "robot"), (settings.Host, settings.Database, settings.Username));
        await using var named = new PostgresStore(Connection + ";Application Name=Invoices", _server);
        await named.ConnectAsync(default);
        Assert.Equal("Invoices", new NpgsqlConnectionStringBuilder(_server.ConnectionStrings[1]).ApplicationName);
    }

    [Theory]
    [InlineData("Host=db;Password=secret;Unknown=secret", "The PostgreSQL connection string is not valid.")]
    // Npgsql would use the login name.
    [InlineData("Host=db;Username=robot;Password=secret", "The PostgreSQL connection string needs a database name. All competing jobs must use the same one.")]
    public void UnusableConnectionStringIsNotRepeatedInTheError(string connection, string message)
    {
        var error = Assert.Throws<CoordinationStoreException>(() => new PostgresStore(connection, _server));
        Assert.Equal(message, error.Message);
        Assert.Null(error.InnerException);
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new PostgresException("relation \"super.coordination\" of db.example.test", "ERROR", "ERROR", "42P01"),
            "The table super.coordination is missing in this PostgreSQL database. Let an administrator run the schema script of this package." },
        { new PostgresException("password for robot", "FATAL", "FATAL", "28P01"), "The PostgreSQL request failed (error 28P01)." },
        { new NpgsqlException("db.example.test", new SocketException((int)SocketError.ConnectionRefused)), "The PostgreSQL request failed (ConnectionRefused)." },
        { new NpgsqlException("db.example.test", new TimeoutException()), "The PostgreSQL request failed (TimeoutException)." }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task ErrorsShowACodeWithoutNames(Exception failure, string message)
    {
        await using var store = await Open();
        _server.Executing = _ => throw failure;
        Assert.Equal(message, (await Assert.ThrowsAsync<CoordinationStoreException>(() => store.AskAsync(new(RecordOperation.Find, "key"), default))).Message);
    }

    [Fact]
    public async Task RealDriverReportsTheCauseWithoutTheServerName()
    {
        await using var store = new PostgresStore("Host=127.0.0.1;Port=1;Database=Locks;Username=robot;Password=not-a-real-secret;Timeout=5");
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.ConnectAsync(default));
        Assert.Equal("The PostgreSQL request failed (ConnectionRefused).", error.Message);
    }

    [Fact]
    public void MissingDriverNamesThePackageToInstall()
    {
        Assert.IsAssignableFrom<DbProviderFactory>(SqlDriver.LoadPostgreSql());
        Assert.Equal("PostgreSQL needs the Super.Missing.Npgsql package. Add version 8.0 to this project.",
            Assert.Throws<CoordinationStoreException>(() => SqlDriver.LoadPostgreSql("Super.Missing.Npgsql")).Message);
    }
}
