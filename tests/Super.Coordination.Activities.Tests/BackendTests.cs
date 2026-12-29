using System.Activities;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Npgsql;
using StackExchange.Redis;
using Xunit;
using Xunit.Abstractions;
using static Super.Coordination.Activities.CoordinationProvider;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// The acceptance checks on real servers, with one process per job. Two processes stand for two robots: they
/// share nothing but the server.
/// </summary>
public sealed class BackendTests(ITestOutputHelper output)
{
    private readonly string _resource = $"test {Guid.NewGuid()}";

    [Theory]
    [Backend(SqlServer, 1)]
    [Backend(SqlServer, 2)]
    [Backend(PostgreSql, 1)]
    [Backend(PostgreSql, 2)]
    [Backend(Redis, 1)]
    [Backend(Redis, 2)]
    [Backend(AzureBlob, 1)]
    [Backend(AzureBlob, 2)]
    public async Task ProcessesNeverExceedTheLimit(CoordinationProvider provider, int limit)
    {
        const int rounds = 6;
        var jobs = Enumerable.Range(0, limit + 2).Select(_ => Backend.Start(provider, _resource, limit, rounds, hold: 200, lease: 15)).ToList();
        try
        {
            var events = (await Task.WhenAll(jobs.Select(job => job.Finishes()))).SelectMany(one => one).ToList();
            Assert.Equal(jobs.Count * rounds, events.Count(one => one.Enter));
            int inside = 0, most = 0;
            foreach (var (enter, _) in events.OrderBy(one => one.Time).ThenBy(one => one.Enter))
                most = Math.Max(most, inside += enter ? 1 : -1);
            output.WriteLine($"{provider}: at most {most} of {jobs.Count} processes were inside at the same time.");
            Assert.Equal(limit, most);
        }
        finally { jobs.ForEach(job => job.Dispose()); }
    }

    // The bounds from docs/coordination.md, plus two seconds for a busy build machine.
    [Theory]
    [Backend(SqlServer, 5, 2)]
    [Backend(PostgreSql, 5, 7)]
    [Backend(Redis, 5, 7)]
    [Backend(AzureBlob, 15, 17)]
    public async Task KilledHolderFreesTheLockWithinTheDocumentedBound(CoordinationProvider provider, int lease, int bound)
    {
        using var holder = Backend.Start(provider, _resource, 1, rounds: 1, hold: 600_000, lease);
        await holder.Enters();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = Backend.Scope(provider, _resource, 1, lease, Make.Step(entered.SetResult));
        var waiter = Task.Run(() => WorkflowInvoker.Invoke(scope));

        // The holder renews its lease from the other process.
        await Task.Delay(TimeSpan.FromSeconds(lease + 1));
        Assert.False(entered.Task.IsCompleted);

        var time = Stopwatch.StartNew();
        holder.Kill();
        await entered.Task.WaitAsync(TimeSpan.FromMinutes(1));
        output.WriteLine($"{provider}: lock free {time.Elapsed.TotalSeconds:0.0} s after the holder was killed (lease {lease} s, bound {bound} s).");
        Assert.InRange(time.Elapsed.TotalSeconds, 0, bound + 2);
        await waiter.WaitAsync(Job.Limit);
    }

    [Theory]
    [Backend(SqlServer, 5)]
    [Backend(PostgreSql, 5)]
    [Backend(Redis, 5)]
    [Backend(AzureBlob, 15)]
    public async Task RevokedLeaseFaultsTheScope(CoordinationProvider provider, int lease)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = Backend.Scope(provider, _resource, 1, lease, Make.Forever(entered.SetResult));
        var job = Task.Run(() => WorkflowInvoker.Invoke(scope));
        await Task.WhenAny(entered.Task, job);
        await Revoke(provider, ResourceKey.Create("lock", _resource));
        var time = Stopwatch.StartNew();
        await Assert.ThrowsAsync<LeaseLostException>(() => job.WaitAsync(Job.Limit));
        output.WriteLine($"{provider}: body stopped {time.Elapsed.TotalSeconds:0.0} s after the server dropped the lease of {lease} s.");
    }

    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task EachStepRunsInOneOfSeveralProcesses(CoordinationProvider provider)
    {
        const int steps = 12;
        var start = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        var jobs = Enumerable.Range(0, 4).Select(_ => Backend.Start(provider, _resource, holders: 0, steps, hold: 50, lease: 15, start)).ToList();
        try
        {
            var events = await Task.WhenAll(jobs.Select(job => job.Finishes()));
            output.WriteLine($"{provider}: the processes ran {string.Join(" + ", events.Select(one => one.Count(entry => entry.Enter)))} of {steps} steps.");
            Assert.Equal(steps, events.Sum(one => one.Count(entry => entry.Enter)));
        }
        finally { jobs.ForEach(job => job.Dispose()); }
    }

    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task StepOfAKilledJobIsTakenOver(CoordinationProvider provider)
    {
        const int lease = 5;
        using var holder = Backend.Start(provider, _resource, holders: 0, rounds: 1, hold: 600_000, lease);
        await holder.Enters();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Next() => Task.Run(() => WorkflowInvoker.Invoke(Backend.Scope(provider, _resource + " 0", 0, lease, Make.Step(entered.SetResult))));
        var waiter = Next();
        // The other process renews its claim, so its long body keeps the step.
        await Task.Delay(TimeSpan.FromSeconds(lease + 1));
        Assert.False(entered.Task.IsCompleted);
        var time = Stopwatch.StartNew();
        holder.Kill();
        await waiter.WaitAsync(TimeSpan.FromMinutes(1));
        Assert.True(entered.Task.IsCompleted);
        output.WriteLine($"{provider}: step taken over {time.Elapsed.TotalSeconds:0.0} s after its job was killed (claim {lease} s).");
        Assert.InRange(time.Elapsed.TotalSeconds, 0, lease + 4);
        // It is done now. A second SetResult would throw.
        await Next().WaitAsync(Job.Limit);
    }

    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task RecordsFollowTheContract(CoordinationProvider provider)
    {
        ICoordinationStore Open() => new CoordinationServices().Open(provider, Backend.Connection(provider));
        await RecordContract.Check(Open, Task.Delay, TimeSpan.FromSeconds(3));
        await RecordContract.CheckRace(Open, jobs: 8, rounds: 100);
        await RecordContract.CheckState(Open, Task.Delay, slow: TimeSpan.FromSeconds(9));
        await RecordContract.CheckLimitRace(Open, Task.Delay, jobs: 16, rounds: 50);
    }

    // Ten permits at once and ten more in three seconds: the shape of the five-minute check in RateLimitTests, but faster.
    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task ThreeProcessesShareTheRateLimit(CoordinationProvider provider)
    {
        const int seconds = 15;
        var end = Stopwatch.GetTimestamp() + (seconds + 5) * Stopwatch.Frequency;
        var jobs = Enumerable.Range(0, 3).Select(_ => Backend.StartLimit(provider, _resource, end)).ToList();
        try
        {
            var events = await Task.WhenAll(jobs.Select(job => job.Finishes()));
            var starts = events.SelectMany(one => one).Select(one => one.Time).Order().ToList();
            output.WriteLine($"{provider}: the processes started {string.Join(" + ", events.Select(one => one.Count))} bodies.");
            // The server granted the first permit up to a second before the body could write its line.
            double Passed(long time) => (time - starts[0]) / (double)Stopwatch.Frequency + 1;
            for (var start = 0; start < starts.Count; start++) Assert.InRange(start + 1, 1, 10 + Passed(starts[start]) / 0.3);
            Assert.InRange(starts.Count(time => Passed(time) <= seconds), 40, 60);
            Assert.All(events, one => Assert.True(one.Count >= 10, "A process got too few permits."));
        }
        finally { jobs.ForEach(job => job.Dispose()); }
    }

    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task ThreeProcessesShareTheCircuit(CoordinationProvider provider)
    {
        long At(double seconds) => (long)(seconds * Stopwatch.Frequency);
        var now = Stopwatch.GetTimestamp();
        // The dependency fails until it is repaired. The break takes two seconds.
        var (repaired, end) = (now + At(9), now + At(16));
        var jobs = Enumerable.Range(0, 3).Select(_ => Backend.StartCircuit(provider, _resource, hold: 300, repaired, end)).ToList();
        try
        {
            var events = await Task.WhenAll(jobs.Select(job => job.Finishes()));
            var calls = events.SelectMany(one => one.Chunk(2).Select(call => (Enter: call[0].Time, Exit: call[1].Time))).OrderBy(call => call.Enter).ToList();
            var tests = calls.Where(call => jobs.Any(job => job.Tests.Contains(call.Enter))).ToList();
            var success = tests.FindIndex(call => call.Exit >= repaired);
            string Seconds(IEnumerable<(long Enter, long Exit)> all) =>
                string.Join(", ", all.Select(call => $"{Stopwatch.GetElapsedTime(now, call.Enter).TotalSeconds:0.00}-{Stopwatch.GetElapsedTime(now, call.Exit).TotalSeconds:0.00}"));
            var log = $"{provider}: {calls.Count} calls at {Seconds(calls)}. Tests at {Seconds(tests)}.";
            output.WriteLine(log);
            Assert.True(success >= 0, log);
            // Every process can have one more call on its way when the fifth failure opens the circuit.
            var first = calls.IndexOf(tests[0]);
            Assert.InRange(first, 5, 7);
            // Then each test is the only call until one succeeds. A failed one starts a whole new break.
            // The clock of a Windows server moves every 16 milliseconds.
            for (var test = 0; test <= success; test++)
            {
                Assert.Equal(tests[test], calls[first + test]);
                Assert.True(calls[first + test + 1].Enter - tests[test].Exit >= (test < success ? At(1.98) : 0), $"Test {test} was not alone. {log}");
            }
            Assert.All(events, one => Assert.Contains(one, call => call.Time > tests[success].Exit));
        }
        finally { jobs.ForEach(job => job.Dispose()); }
    }

    [Theory]
    [Backend(SqlServer)]
    [Backend(PostgreSql)]
    [Backend(Redis)]
    public async Task TestOfAKilledJobIsTakenOver(CoordinationProvider provider)
    {
        const int lease = 5;
        var first = Backend.Circuit(provider, _resource, threshold: 1, Make.Step(() => throw new DependencyException()));
        Assert.Throws<DependencyException>(() => WorkflowInvoker.Invoke(first, Job.Limit));
        var get = Backend.GetCircuit(provider, _resource);
        await Backend.WaitForHalfOpen(get, Clock.System);
        using var tester = Backend.StartCircuit(provider, _resource, hold: 600_000, 0, 0);
        await tester.Enters(requireTest: true);

        // Check the claim during the original wait, without delaying the competing call for another read.
        var interval = TimeSpan.FromSeconds(lease + 1);
        var renewal = Task.Delay(interval);
        var (state, retry) = Backend.ReadCircuit(get, interval);
        output.WriteLine($"{provider}: matched the child's half-open test and entry. State {state}, RetryAfter {retry}, lease {lease} s.");
        Assert.Equal(CircuitState.HalfOpen, state);
        Assert.True(retry > TimeSpan.Zero, "The confirmed tester had no active lease at the first state check.");
        await renewal;
        Assert.False(tester.HasExited, "The confirmed half-open tester exited before the renewal check.");

        var ran = false;
        void Next(TimeSpan timeout) =>
            WorkflowInvoker.Invoke(Backend.Circuit(provider, _resource, threshold: 1, Make.Step(() => ran = true)), timeout);
        // The other process renews its test, so its long body keeps everybody else out.
        output.WriteLine($"{provider}: checking exclusivity with the tester still running after {interval.TotalSeconds} s.");
        Assert.InRange(Assert.Throws<CircuitOpenException>(() => Next(Job.Limit)).RetryAfter.TotalSeconds, 0.1, lease);
        Assert.False(ran);

        tester.Kill();
        var time = Stopwatch.StartNew();
        var bound = TimeSpan.FromSeconds(lease + 2);
        var poll = TimeSpan.FromMilliseconds(100);
        for (var left = bound - time.Elapsed; left > TimeSpan.Zero; left = bound - time.Elapsed)
        {
            try { Next(left); break; }
            catch (CircuitOpenException) when (!ran)
            {
                if (time.Elapsed + poll >= bound) break;
                await Task.Delay(poll);
            }
        }
        Assert.True(ran, $"{provider}: no takeover within {bound.TotalSeconds} s after killing the tester.");
        output.WriteLine($"{provider}: next test {time.Elapsed.TotalSeconds:0.0} s after the tester was killed (lease {lease} s).");
        Assert.InRange(time.Elapsed.TotalSeconds, 0, lease + 2);
    }

    [Theory]
    [Backend(PostgreSql)]
    public async Task PostgresClaimThatWaitsForItsRowGetsItsWholeTime(CoordinationProvider provider)
    {
        await using var other = new NpgsqlConnection(Backend.Connection(provider));
        await other.OpenAsync();
        async Task<object?> Run(string text)
        {
            await using var command = new NpgsqlCommand(text, other);
            command.Parameters.AddWithValue("@key", _resource);
            return await command.ExecuteScalarAsync();
        }
        await Run("INSERT INTO super.coordination (resource_key, owner, done, expires_at) VALUES (@key, 'a', false, '2026-01-01')");
        await using var store = new CoordinationServices().Open(provider, Backend.Connection(provider));
        await store.ConnectAsync(default);
        await using var transaction = await other.BeginTransactionAsync();
        await Run("SELECT owner FROM super.coordination WHERE resource_key = @key FOR UPDATE");
        var claim = store.AskAsync(new(RecordOperation.Claim, _resource, "b", TimeSpan.FromSeconds(60)), default);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.False(claim.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal(RecordState.Changed, (await claim).State);
        var left = (double)(await Run("""
            SELECT CAST(extract(epoch FROM expires_at - clock_timestamp()) AS double precision)
            FROM super.coordination WHERE resource_key = @key AND owner = 'b'
            """))!;
        Assert.InRange(left, 57.5, 60);
    }

    // On PostgreSQL all tests use a login that has only this role.
    [Theory]
    [Backend(SqlServer)]
    public async Task SqlServerRoleHasEveryPermissionThatAJobNeeds(CoordinationProvider provider)
    {
        await using var sql = new SqlConnection(Backend.Connection(provider));
        await sql.OpenAsync();
        async Task<object?> Run(string text, params (string Name, object Value)[] values)
        {
            await using var command = new SqlCommand(text, sql);
            foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
            return await command.ExecuteScalarAsync();
        }
        // An administrator can run the script again at any time.
        await Run(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Schema", "sqlserver.sql")));
        var user = $"test_{Guid.NewGuid():N}";
        await Run($"CREATE USER {user} WITHOUT LOGIN; ALTER ROLE super_coordination ADD MEMBER {user}; EXECUTE AS USER = '{user}';");
        try
        {
            foreach (var (_, statement) in SqlRecords.Statements)
                Assert.NotNull(await Run(statement, ("@key", _resource), ("@owner", "a"), ("@time", 60_000L), ("@outputs", "{}"),
                    ("@limit", 60_000L), ("@previous", "")));
            await Assert.ThrowsAsync<SqlException>(() => Run("DROP TABLE super.coordination;"));
        }
        finally { await Run($"REVERT; DROP USER {user};"); }
    }

    // The default of Azure SQL Database. Readers then use row versions unless a hint asks for locks.
    [Theory]
    [Backend(SqlServer)]
    public async Task SqlServerWorksWithReadCommittedSnapshot(CoordinationProvider provider)
    {
        var server = Backend.Connection(provider);
        var name = $"super_{Guid.NewGuid():N}";
        var connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
        static async Task<object?> Run(string connection, string text)
        {
            await using var sql = new SqlConnection(connection);
            await sql.OpenAsync();
            await using var command = new SqlCommand(text, sql) { CommandTimeout = 120 };
            return await command.ExecuteScalarAsync();
        }
        await Run(server, $"CREATE DATABASE {name};");
        try
        {
            await Run(server, $"ALTER DATABASE {name} SET READ_COMMITTED_SNAPSHOT ON;");
            var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Schema", "sqlserver.sql"));
            await Run(connection, script);
            // The second run finds an expired row and one that is still valid.
            await Run(connection, """
                INSERT INTO super.coordination (resource_key, owner, done, expires_at)
                VALUES ('old', 'a', 1, '2026-01-01'), ('new', 'a', 1, '9999-01-01');
                """);
            await Run(connection, script);
            Assert.Equal("new", await Run(connection, "SELECT STRING_AGG(resource_key, ',') FROM super.coordination;"));
            await RecordContract.Check(() => new CoordinationServices().Open(provider, connection), Task.Delay, TimeSpan.FromSeconds(3));
            await RecordContract.CheckState(() => new CoordinationServices().Open(provider, connection), Task.Delay, slow: TimeSpan.FromSeconds(9));
        }
        finally { await Run(server, $"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name};"); }
    }

    private static async Task Revoke(CoordinationProvider provider, string key)
    {
        var connection = Backend.Connection(provider);
        switch (provider)
        {
            case SqlServer:
                await using (var sql = new SqlConnection(connection))
                {
                    await sql.OpenAsync();
                    // The view shows the first 32 characters of the lock name.
                    await using var kill = new SqlCommand("""
                        DECLARE @kill nvarchar(40);
                        SELECT @kill = CONCAT(N'KILL ', request_session_id) FROM sys.dm_tran_locks
                        WHERE resource_type = N'APPLICATION' AND CHARINDEX(@name, resource_description) > 0;
                        EXEC (@kill);
                        """, sql);
                    kill.Parameters.AddWithValue("@name", key[..32]);
                    await kill.ExecuteNonQueryAsync();
                }
                break;
            case PostgreSql:
                await using (var postgres = new NpgsqlConnection(connection))
                {
                    await postgres.OpenAsync();
                    await using var delete = new NpgsqlCommand("DELETE FROM super.coordination WHERE resource_key = @key", postgres);
                    delete.Parameters.AddWithValue("@key", key + ":0");
                    Assert.Equal(1, await delete.ExecuteNonQueryAsync());
                }
                break;
            case Redis:
                await using (var redis = await ConnectionMultiplexer.ConnectAsync(connection))
                    Assert.True(await redis.GetDatabase().KeyDeleteAsync(key));
                break;
            default:
                var url = new UriBuilder(connection);
                url.Path += $"/{key.Replace(':', '/')}/0";
                url.Query = "comp=lease&" + url.Query[1..];
                using (var client = new HttpClient())
                using (var request = new HttpRequestMessage(HttpMethod.Put, url.Uri))
                {
                    request.Headers.Add("x-ms-version", "2021-12-02");
                    request.Headers.Add("x-ms-lease-action", "break");
                    request.Headers.Add("x-ms-lease-break-period", "0");
                    (await client.SendAsync(request)).EnsureSuccessStatusCode();
                }
                break;
        }
    }
}
