using System.Data.Common;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Super.Coordination.Activities.Tests;

public sealed class SqlStoreTests
{
    private const string Connection = "Server=db.example.test;Database=Locks;User ID=robot;Password=not-a-real-secret";
    private static readonly LeaseRequest Lock = new(ResourceKey.Create("lock", "ledger"), 1, TimeSpan.FromSeconds(30));
    private static readonly LeaseRequest Semaphore = new(ResourceKey.Create("semaphore", "ledger"), 2, TimeSpan.FromSeconds(30));
    private readonly FakeSql _server = new();

    private async Task<SqlStore> Open()
    {
        var store = new SqlStore(Connection, _server);
        await store.ConnectAsync(default);
        return store;
    }

    [Fact]
    public async Task HoldsOneApplicationLockPerConnection()
    {
        await using var first = await Open();
        await using var second = await Open();
        var lease = await first.TryAcquireAsync(Lock, default);
        Assert.Equal([Lock.Key + ":0"], _server.Locks);
        Assert.True(await lease!.RenewAsync(default));
        Assert.Null(await second.TryAcquireAsync(Lock, default));

        Assert.True(await lease.ReleaseAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
        Assert.False(await lease.RenewAsync(default));
        Assert.NotNull(await second.TryAcquireAsync(Lock, default));
    }

    [Fact]
    public async Task SemaphoreHasOneLockPerHolder()
    {
        for (var round = 0; round < 10; round++)
        {
            await using var first = await Open();
            await using var second = await Open();
            await using var third = await Open();
            var lease = await first.TryAcquireAsync(Semaphore, default);
            Assert.NotNull(await second.TryAcquireAsync(Semaphore, default));
            Assert.Null(await third.TryAcquireAsync(Semaphore, default));
            Assert.Equal([Semaphore.Key + ":0", Semaphore.Key + ":1"], _server.Locks.Order());
            await lease!.ReleaseAsync(default);
            Assert.NotNull(await third.TryAcquireAsync(Semaphore, default));
        }
        Assert.Empty(_server.Locks);
    }

    [Fact]
    public async Task EndedSessionIsALossThatNoReconnectHides()
    {
        await using var store = await Open();
        var lease = await store.TryAcquireAsync(Lock, default);
        _server.Kill();
        Assert.False(await lease!.RenewAsync(default));
        Assert.False(await lease.ReleaseAsync(default));
        // Only an explicit new attempt connects again.
        await store.ConnectAsync(default);
        Assert.False(await lease.RenewAsync(default));
        Assert.NotNull(await store.TryAcquireAsync(Lock, default));
    }

    [Fact]
    public async Task BrokenConnectionDuringACheckIsALossButATimeoutIsNot()
    {
        await using var store = await Open();
        var lease = await store.TryAcquireAsync(Lock, default);
        _server.Executing = _ => throw new TimeoutException();
        await Assert.ThrowsAsync<CoordinationStoreException>(() => lease!.RenewAsync(default));
        _server.Executing = _ =>
        {
            _server.Kill();
            throw new TimeoutException();
        };
        Assert.False(await lease!.RenewAsync(default));
    }

    [Fact]
    public async Task SilentServerIsALossAfterTheDocumentedTime()
    {
        var clock = new ManualClock();
        var session = new LeaseSession(() => new SqlStore(Connection, _server), Lock, clock);
        Assert.True(await session.AcquireAsync(TimeSpan.Zero, default));
        var checks = 0;
        _server.Executing = _ =>
        {
            Interlocked.Increment(ref checks);
            throw new TimeoutException();
        };
        await clock.Advance(2.9);
        Assert.Equal(0, checks);
        // The first check comes after 3 seconds. Without an answer there is one more every second.
        await clock.Advance(10.5);
        Assert.Equal(11, checks);
        Assert.False(session.IsLost);
        await clock.Advance(0.1);
        await session.Lost.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False((await session.EndAsync()).Held);
    }

    [Fact]
    public async Task FailedAttemptClosesTheConnectionBecauseTheLockMayBeHeld()
    {
        await using var store = await Open();
        _server.Executing = _ => throw new TimeoutException("db.example.test did not answer.");
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("The SQL Server request failed (TimeoutException).", error.Message);
        Assert.Equal(0, _server.Open);
        _server.Executing = _ => Task.CompletedTask;
        await store.ConnectAsync(default);
        _server.Refuse = true;
        error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.TryAcquireAsync(Lock, default));
        Assert.Equal("SQL Server refused the application lock.", error.Message);
        Assert.Equal(0, _server.Open);
    }

    [Fact]
    public async Task DriverErrorDuringACancellationIsACancellation()
    {
        await using var store = await Open();
        using var cancel = new CancellationTokenSource();
        _server.Executing = _ =>
        {
            cancel.Cancel();
            throw new TimeoutException("Operation cancelled by user.");
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.TryAcquireAsync(Lock, cancel.Token));
        Assert.Equal(0, _server.Open);
    }

    [Theory]
    [InlineData("")]
    // Settings of a reporting job. Each of them could move the lock to another session or server.
    [InlineData(";Pooling=true;Enlist=true;Connect Retry Count=3;Application Intent=ReadOnly")]
    public async Task ConnectionSettingsKeepTheLockTiedToOneSession(string more)
    {
        await using (var store = new SqlStore(Connection + more, _server)) await store.ConnectAsync(default);
        var settings = new SqlConnectionStringBuilder(Assert.Single(_server.ConnectionStrings));
        // Replicas do not share their locks, so all jobs have to reach the primary.
        Assert.Equal(ApplicationIntent.ReadWrite, settings.ApplicationIntent);
        Assert.False(settings.Pooling);
        Assert.False(settings.Enlist);
        Assert.Equal(0, settings.ConnectRetryCount);
        Assert.Equal("Super.Coordination.Activities", settings.ApplicationName);
        Assert.Equal(("db.example.test", "Locks", "robot"), (settings.DataSource, settings.InitialCatalog, settings.UserID));

        await using var named = new SqlStore(Connection + ";Application Name=Invoices", _server);
        await named.ConnectAsync(default);
        Assert.Equal("Invoices", new SqlConnectionStringBuilder(_server.ConnectionStrings[1]).ApplicationName);
        // A connection that is still open stays.
        await named.ConnectAsync(default);
        Assert.Equal(2, _server.ConnectionStrings.Count);
    }

    [Theory]
    [InlineData("Server=db;Password=secret;Unknown=secret")]
    [InlineData("Password='secret")]
    public void InvalidConnectionStringIsNotRepeatedInTheError(string connection)
    {
        var error = Assert.Throws<CoordinationStoreException>(() => new SqlStore(connection, _server));
        Assert.Equal("The SQL Server connection string is not valid.", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void NeedsTheNameOfTheDatabaseThatKeepsTheLocks()
    {
        // Two logins can have different default databases and would not exclude each other.
        var error = Assert.Throws<CoordinationStoreException>(() => new SqlStore("Server=db.example.test;Integrated Security=true", _server));
        Assert.Contains("needs a database name", error.Message);
        Assert.DoesNotContain("example", error.ToString());
    }

    [Fact]
    public async Task RecordsFollowTheContract()
    {
        await RecordContract.Check(() => new SqlStore(Connection, _server), Task.Delay, TimeSpan.FromMilliseconds(300));
        await RecordContract.CheckState(() => new SqlStore(Connection, _server), Task.Delay, slow: TimeSpan.FromSeconds(9));
    }

    [Fact]
    public async Task ClaimSurvivesABrokenConnection()
    {
        await using var store = await Open();
        var claim = new Claim(store, "key", TimeSpan.FromMinutes(1));
        await claim.TryAsync(default);
        _server.Disconnect();
        Assert.True(await claim.RenewAsync(default));
        Assert.Equal(2, _server.ConnectionStrings.Count);
    }

    [Fact]
    public async Task MissingTableNamesTheScript()
    {
        await using var store = await Open();
        _server.Executing = _ => throw new Numbered(208);
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.AskAsync(new(RecordOperation.Find, "key"), default));
        Assert.Equal("The table super.coordination is missing in this SQL Server database. Let an administrator run the schema script of this package.", error.Message);
        _server.Executing = _ => throw new Numbered(229);
        error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.AskAsync(new(RecordOperation.Find, "key"), default));
        Assert.Equal("The SQL Server request failed (error 229).", error.Message);
    }

    private sealed class Numbered(int number) : Exception("Invalid object name on db.example.test.")
    {
        public int Number => number;
    }

    [Fact]
    public async Task RealDriverReportsAnErrorNumberWithoutTheServerName()
    {
        await using var store = new SqlStore("Server=tcp:127.0.0.1,1;Database=Locks;User ID=robot;Password=not-a-real-secret;Connect Timeout=5");
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => store.ConnectAsync(default));
        Assert.Matches(@"^The SQL Server request failed \(error -?\d+\)\.$", error.Message);
        Assert.DoesNotContain("not-a-real-secret", error.ToString());
    }

    [Fact]
    public void MissingDriverNamesThePackageToInstall()
    {
        Assert.IsAssignableFrom<DbProviderFactory>(SqlDriver.LoadSqlServer());
        var error = Assert.Throws<CoordinationStoreException>(() => SqlDriver.LoadSqlServer("Super.Missing.SqlClient"));
        Assert.Contains("SQL Server needs the Super.Missing.SqlClient package. Add version 6.1, or 5.2 if the project targets .NET 6 to this project.", error.Message);
        // The assembly loads but has no usable factory, like a driver that is too new for the project.
        error = Assert.Throws<CoordinationStoreException>(() => SqlDriver.LoadSqlServer("Super.TestFixtures"));
        Assert.Contains("does not support the .NET version of this project", error.Message);
    }
}
