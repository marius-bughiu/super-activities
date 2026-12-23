using System.Net;
using Super.Extensions;
using Super.Orchestrator;
using Xunit;
using static Super.Extensions.Core.Tests.OrchestratorFixture;

namespace Super.Extensions.Core.Tests;

public sealed class OrchestratorAuthenticationTests
{
    private const string Grant = """{"access_token":"token-synthetic-32545","expires_in":60}""";
    private const string Second = """{"access_token":"second","expires_in":3600}""";
    private const string Reflected = Access + " " + Personal + " " + Secret;

    [Fact]
    public async Task EachGrantRefreshesBeforeItsOwnExpiry()
    {
        using var wire = new OrchestratorFixture();
        wire.RateLimit("120");
        wire.Enqueue(Grant);
        wire.Enqueue(Empty);
        wire.Enqueue(Empty);
        wire.Enqueue(Second);
        wire.Enqueue(Empty);
        wire.Enqueue(Empty);
        wire.Enqueue(Grant);
        wire.Enqueue(Empty);
        using var client = wire.Bind("OR.Default");
        await client.ListJobsAsync(Folder);
        foreach (var seconds in new[] { 53, 1, 3539, 1 })
        {
            wire.Now = wire.Now.AddSeconds(seconds);
            await client.ListJobsAsync(Folder);
        }
        Assert.Equal(4, wire.Sent.Count(r => r.Method == "POST"));
        Assert.Equal([Access, Access, "second", "second", Access],
            wire.Sent.Where(r => r.Method == "GET").Select(r => r.Bearer!["Bearer ".Length..]));
    }

    [Fact]
    public async Task ApplicationRefreshIsSingleFlightEvenWhenConcurrentPagesRejectOneToken()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int grants = 0, pending = 0;
        using var wire = new OrchestratorFixture
        {
            Reply = async (request, token) =>
            {
                if (request.Method == "POST") return Json(Interlocked.Increment(ref grants) == 1 ? Grant : Second);
                if (request.Bearer == "Bearer second") return Json(Empty);
                if (Interlocked.Increment(ref pending) == 2) both.TrySetResult();
                await both.Task.WaitAsync(token);
                return Json(Reflected, 401);
            }
        };
        using var client = wire.Bind("OR.Default");
        await Task.WhenAll(client.ListJobsAsync(Folder, cancellationToken: limit.Token),
            client.ListJobsAsync(OrchestratorFolder.ById(25), cancellationToken: limit.Token));
        Assert.Equal(2, grants);
        Assert.Equal(2, pending);
        Assert.Equal(2, wire.Sent.Count(r => r.Bearer == "Bearer second"));
    }

    [Fact]
    public async Task NoGrantIsReusedAcrossClientBindings()
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(Grant);
        wire.Enqueue(Empty);
        wire.Enqueue(Second);
        wire.Enqueue(Empty);
        wire.Enqueue(Empty);
        using var first = wire.Bind("OR.Default");
        using var second = wire.Bind("OR.Default");
        await first.ListJobsAsync(Folder);
        await second.ListJobsAsync(Folder);
        await first.ListJobsAsync(Folder);
        Assert.Equal(["Bearer " + Access, "Bearer second", "Bearer " + Access],
            wire.Sent.Where(r => r.Method == "GET").Select(r => r.Bearer));
    }

    [Theory]
    [InlineData(true, 401, 4)]
    [InlineData(true, 403, 2)]
    [InlineData(false, 401, 1)]
    [InlineData(false, 403, 1)]
    [InlineData(false, 302, 1)]
    [InlineData(false, 500, 1)]
    public async Task RefreshesOnlyOnceAndOnlyForRenewableCredentials(bool external, int status, int expected)
    {
        using var wire = new OrchestratorFixture();
        if (external) wire.Enqueue(Grant);
        wire.Enqueue(Reflected, status);
        if (external) wire.Enqueue(Second);
        wire.Enqueue(Reflected, status);
        using var client = wire.Bind(external ? "OR.Default" : null);
        var failure = await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder));
        Assert.Equal((HttpStatusCode)status, failure.StatusCode);
        Assert.Equal(expected, wire.Sent.Count);
        Sanitized(failure);
    }

    [Theory]
    [InlineData(Reflected)]
    [InlineData("""{"access_token":"a\r\nb","expires_in":3600}""")]
    [InlineData("""{"access_token":null,"expires_in":3600}""")]
    [InlineData("""{"access_token":"token-synthetic-32545","expires_in":0}""")]
    [InlineData("""{"access_token":"token-synthetic-32545"}""")]
    public async Task MalformedGrantsNeverReachTheApi(string response)
    {
        using var wire = new OrchestratorFixture();
        wire.Enqueue(response);
        using var client = wire.Bind("OR.Default");
        Sanitized(await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder)));
        Assert.Equal("POST", Assert.Single(wire.Sent).Method);
    }

    [Fact]
    public async Task TransportExceptionsTimeoutsAndInvalidBodiesStayPrivate()
    {
        using var wire = new OrchestratorFixture();
        using var client = wire.Bind();
        foreach (Exception error in new Exception[] { new HttpRequestException(Reflected), new TaskCanceledException(Reflected) })
        {
            wire.Reply = (_, _) => throw error;
            Sanitized(await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder)));
        }
        wire.Reply = null;
        wire.Enqueue(Reflected);
        Sanitized(await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder)));
        wire.Enqueue(new string('x', 8 * 1024 * 1024 + 1));
        Sanitized(await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(Folder)));
        using var stop = new CancellationTokenSource();
        wire.Reply = (_, _) => { stop.Cancel(); throw new OperationCanceledException(Reflected); };
        Sanitized(await Assert.ThrowsAsync<OperationCanceledException>(() =>
            client.ListJobsAsync(Folder, cancellationToken: stop.Token)));
    }

#pragma warning disable SUPEREXP001
    [Fact]
    public void MissingSecretsAssetNamesAndProviderFailuresNeverEscapeBinding()
    {
        using var settings = new OrchestratorFixture();
        Assert.Throws<ArgumentOutOfRangeException>(() => OrchestratorClient.WithPersonalAccessToken(Deployment, settings, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrchestratorClient.WithExternalApplication(Deployment, settings, "OR.Default", 6));
        Assert.Throws<ArgumentNullException>(() => OrchestratorClient.WithExternalApplication(Deployment, settings, null!));
        Sanitized(Assert.Throws<OrchestratorException>(() => OrchestratorClient.WithExternalApplication(Deployment, settings, "")));
        foreach (var value in new[] { "", null, "asset:" + Reflected, " " })
        {
            settings.ResolveValue = (key, secret) => secret ? value : key.EndsWith("ClientId") ? "app" : null;
            Sanitized(Assert.Throws<OrchestratorException>(() => OrchestratorClient.WithPersonalAccessToken(Deployment, settings)));
            Sanitized(Assert.Throws<OrchestratorException>(() => OrchestratorClient.WithExternalApplication(Deployment, settings, "OR.Default")));
        }
        settings.ResolveValue = (_, secret) => secret ? throw new Exception(Reflected) : null;
        Sanitized(Assert.Throws<OrchestratorException>(() => OrchestratorClient.WithPersonalAccessToken(Deployment, settings)));
    }
#pragma warning restore SUPEREXP001

    private static void Sanitized(Exception error)
    {
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Access, error.ToString());
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.DoesNotContain(Personal, error.ToString());
    }
}
