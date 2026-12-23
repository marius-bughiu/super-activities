using System.Globalization;
using System.Net;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

public sealed class OrchestratorRetryTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task HonorsMinimumDelayAndStopsAtTheConfiguredLimit(int retries)
    {
        using var wire = new OrchestratorFixture();
        for (int i = 0; i <= retries; i++) wire.RateLimit("10");
        wire.Enqueue(Empty);
        using var client = wire.Bind(retries: retries);
        var failure = await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder));
        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Equal(1 + retries, wire.Sent.Count);
        Assert.Equal(retries, wire.Waits.Count);
        Assert.All(wire.Waits, wait => Assert.InRange(wait.TotalSeconds, 10.02, 10.25));
        Assert.Single(wire.Responses);
    }

    [Fact]
    public async Task UnauthorizedRefreshDoesNotResetThePagesThrottlingBudget()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue("""{"access_token":"a","expires_in":3600}""");
        wire.RateLimit("3");
        wire.Enqueue(Secret, 401);
        wire.Enqueue("""{"access_token":"b","expires_in":3600}""");
        wire.RateLimit("3");
        wire.Enqueue(Empty);
        using var client = wire.Bind("OR.Default", retries: 1);
        var failure = await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder));
        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Single(wire.Waits);
        Assert.Single(wire.Responses);
    }

    [Fact]
    public async Task IdentityAndApiUseTheSameDateAndDeltaRulesAndFreshRequests()
    {
        using var wire = new OrchestratorFixture();
        wire.RateLimit(wire.Now.AddSeconds(6).ToString("R", CultureInfo.InvariantCulture));
        wire.Enqueue("""{"access_token":"a","expires_in":3600}""");
        wire.RateLimit(null);
        wire.RateLimit("0");
        wire.RateLimit(wire.Now.ToString("R", CultureInfo.InvariantCulture));
        wire.Enqueue(Empty);
        using var client = wire.Bind("OR.Default");
        Assert.Empty((await client.ListJobsAsync(Folder)).Jobs);
        Assert.Equal(6, wire.Sent.Count);
        Assert.Equal(wire.Sent.First().Content, wire.Sent.Skip(1).First().Content);
        Assert.Collection(wire.Waits,
            w => Assert.InRange(w.TotalSeconds, 6, 6.25),
            w => Assert.InRange(w.TotalSeconds, 1, 1.25),
            w => Assert.InRange(w.TotalSeconds, 0.02, 0.25),
            w => Assert.InRange(w.TotalSeconds, 0.02, 0.25));
    }

    [Theory]
    [InlineData("121")]
    [InlineData("bad")]
    [InlineData("86400")]
    public async Task NeverRetriesEarlyWhenTheHeaderIsUnusable(string delay)
    {
        using var wire = new OrchestratorFixture();
        wire.RateLimit(delay);
        using var client = wire.Bind();
        var failure = await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder));
        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Single(wire.Sent);
        Assert.Empty(wire.Waits);
    }

    [Fact]
    public async Task CancellingWhileRateLimitedStopsTheWaitBeforeRetry()
    {
        using var stop = new CancellationTokenSource();
        using var wire = new OrchestratorFixture
        {
            Wait = (_, token) => { stop.Cancel(); return Task.FromCanceled(token); }
        };
        wire.RateLimit("60");
        using var client = wire.Bind();
        var failure = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            client.ListJobsAsync(Folder, cancellationToken: stop.Token));
        Assert.Equal(stop.Token, failure.CancellationToken);
        Assert.Single(wire.Sent);
    }

    [Fact]
    public async Task ConcurrencyIsSharedAcrossClientsAndIndependentAcrossTenants()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var wire = new OrchestratorFixture
        {
            Reply = async (_, token) =>
            {
                await release.Task.WaitAsync(token);
                return Json(Empty);
            }
        };
        var firstTenant = OrchestratorDeployment.Cloud("shared", "t1");
        using var a = wire.Bind(tenant: firstTenant);
        using var b = wire.Bind(tenant: OrchestratorDeployment.Cloud("shared", "t1"));
        using var c = wire.Bind(tenant: OrchestratorDeployment.Cloud("shared", "t2"));
        var calls = Enumerable.Range(0, 7).Select(i =>
            (i % 2 == 0 ? a : b).ListJobsAsync(Folder, cancellationToken: limit.Token)).ToList();
        try
        {
            Assert.Equal(4, wire.Sent.Count);
            calls.Add(c.ListJobsAsync(Folder, cancellationToken: limit.Token));
            Assert.Equal(5, wire.Sent.Count);
            using var cancel = new CancellationTokenSource();
            var waiting = b.ListJobsAsync(Folder, cancellationToken: cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.Equal(5, wire.Sent.Count);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(calls);
        Assert.Equal(8, wire.Sent.Count);
    }
}
