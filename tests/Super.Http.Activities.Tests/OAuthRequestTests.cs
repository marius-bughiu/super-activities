using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;
using Xunit;

namespace Super.Http.Activities.Tests;

/// <summary>Sharing and reuse across the cache, protocol and real TLS connections.</summary>
public sealed class OAuthRequestTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private static HttpProfile Profile(OutboundTestServer server) => OutboundHttp.Resolve(new RunConfiguration(
        inputs: new() { [HttpProfile.SettingsKey] = JsonSerializer.Serialize(
            new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = 10000 }) },
        environment: _ => null, machine: () => new Dictionary<string, string>())).Profile;

    private static string Issued(string access, string refresh, int seconds = 3600) => JsonSerializer.Serialize(
        new { access_token = access, refresh_token = refresh, token_type = "Bearer", expires_in = seconds });

    [Fact]
    public async Task ARotatedRefreshTokenReusesItsAccessTokenAndRenewsItOnceNearExpiry()
    {
        var replies = new OutboundTestServer.Replies((200, Issued("a1", "r1")), (200, Issued("a2", "r2", 7200)));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var profile = Profile(server);
        // Only the cache uses this clock. The protocol stamps responses with the real time.
        var clock = DateTimeOffset.UtcNow;
        var cache = new OAuthCache(() => clock);
        Task<OAuthResult> Refresh(string token) => new OAuthRequest
        {
            Endpoint = server.Endpoint, Client = "fixture", Profile = profile, Grant = OAuthGrant.RefreshToken,
            Authentication = OAuthClientAuthentication.None, Refresh = token
        }.GetAsync(cache, default);

        var first = await Refresh("r0");
        Assert.Equal("r1", first.RefreshToken);
        Assert.Same(first, await Refresh("r1"));
        Assert.Same(first, await Refresh("r0"));
        Assert.Contains("refresh_token=r0", Assert.Single(replies.Requests).Body);

        clock = clock.AddMinutes(59).AddSeconds(30);
        var second = await Refresh("r1");
        Assert.Equal(("a2", "r2"), (second.AccessToken, second.RefreshToken));
        Assert.Same(second, await Refresh("r2"));
        Assert.Equal(2, replies.Requests.Count);
        Assert.Contains("refresh_token=r1", replies.Requests[1].Body);
    }

    [Fact]
    public async Task ASharedRequestKeepsItsCertificateAfterTheFirstCallerCancels()
    {
        // The server handles one connection at a time. Hold it with another client
        // so that cancellation comes before the TLS handshake of the shared request.
        var busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replies = new OutboundTestServer.Replies((200, Issued("a1", "r1")), (200, Issued("a2", "r2")));
        await using var server = new OutboundTestServer(requireClient: true)
        {
            Reply = async (stream, headers, token) =>
            {
                busy.TrySetResult();
                await release.Task.WaitAsync(token);
                await replies.Send(stream, headers, token);
            }
        };
        using var certificate = server.IssueClient();
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, certificate.Export(X509ContentType.Pfx));
            var profile = Profile(server);
            var cache = new OAuthCache();
            Task<OAuthResult> Get(string client, CancellationToken cancellation) => new OAuthRequest
            {
                Endpoint = server.Endpoint, Client = client, Profile = profile, Pfx = file, MutualTls = true,
                Authentication = OAuthClientAuthentication.None
            }.GetAsync(cache, cancellation);

            var other = Get("other", default);
            await busy.Task.WaitAsync(Limit);
            using var cancel = new CancellationTokenSource();
            var first = Get("fixture", cancel.Token);
            var second = Get("fixture", default);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Limit));
            release.SetResult();
            Assert.Equal("a1", (await other.WaitAsync(Limit)).AccessToken);
            Assert.Equal("a2", (await second.WaitAsync(Limit)).AccessToken);
            Assert.Equal(certificate.Thumbprint, server.ClientThumbprint);
            Assert.Equal(2, replies.Requests.Count);
        }
        finally { File.Delete(file); }
    }
}
