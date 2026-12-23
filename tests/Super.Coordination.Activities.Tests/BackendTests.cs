using System.Activities;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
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
