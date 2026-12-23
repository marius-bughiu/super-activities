using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class OutboundTransportTests
{
    [Fact]
    public async Task PrivateAuthorityIsTrustedOnlyByTheConfiguredProfile()
    {
        await using var server = new OutboundTestServer();
        var standard = OutboundHttp.Resolve(Settings(new { proxyMode = "none", requestTimeoutMs = 10000 }));
        var custom = OutboundHttp.Resolve(Settings(new
        {
            proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = 10000
        }));

        AssertTlsFailure(await standard.CheckAsync(server.Endpoint));
        Assert.Null(server.Method);
        AssertSuccess(await custom.CheckAsync(server.Endpoint));
        Assert.Equal("HEAD", server.Method);
        using var client = custom.CreateClient();
        using var response = await client.GetAsync(server.Endpoint);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("GET", server.Method);
        AssertTlsFailure(await standard.CheckAsync(server.Endpoint));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TrustedAuthorityDoesNotOverrideExpiryOrHostValidation(bool expired, bool wrongHost)
    {
        await using var server = new OutboundTestServer(expired: expired, wrongHost: wrongHost);
        var transport = OutboundHttp.Resolve(Settings(new
        {
            proxyMode = "none", caBundle = server.Bundle, requestTimeoutMs = 10000
        }));

        AssertTlsFailure(await transport.CheckAsync(server.Endpoint));
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task Tls13MinimumCannotNegotiateWithATls12OnlyCollector()
    {
        await using var server = new OutboundTestServer();
        var transport = OutboundHttp.Resolve(Settings(new
        {
            proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.3", requestTimeoutMs = 10000
        }));

        AssertTlsFailure(await transport.CheckAsync(server.Endpoint));
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task MutualTlsNeedsTheConfiguredClientAndKeepsItOffIdentityRequests()
    {
        await using var server = new OutboundTestServer(requireClient: true);
        using var certificate = server.IssueClient();
        var settings = OutboundSettings.Read(Settings(new
        {
            proxyMode = "none", caBundle = server.Bundle, requestTimeoutMs = 10000
        }));
        var anonymous = OutboundHttp.CreateForTests(settings);
        var authenticated = OutboundHttp.CreateForTests(settings, certificate);

        using var publicOnly = X509Certificate2.CreateFromPem(certificate.ExportCertificatePem());
        Assert.Throws<ArgumentException>(() => OutboundHttp.CreateForTests(settings, publicOnly));
        Assert.False(anonymous.SharesTransportWith(authenticated));
        AssertTlsFailure(await anonymous.CheckAsync(server.Endpoint));
        Assert.Null(server.Method);
        AssertSuccess(await authenticated.CheckAsync(server.Endpoint));
        Assert.Equal(certificate.Thumbprint, server.ClientThumbprint);
        Assert.Equal("HEAD", server.Method);

        using var identity = authenticated.CreateIdentityClient();
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            using var response = await identity.GetAsync(server.Endpoint);
        });
        Assert.Equal("HEAD", server.Method);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitProxyChallengesForCredentialAssetAndNeverForwardsItToTheOrigin(bool accepted)
    {
        const string user = "fixture-user";
        const string password = "synthetic-proxy-secret";
        var encoded = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{user}:{password}"));
        await using var server = new OutboundTestServer(proxyAuthorization: accepted ? $"Basic {encoded}" : "Basic rejected");
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        using var secret = SafeCaptureTests.SecureText(password);
        var settings = new RunConfiguration(runtime: runtime, inputs: new()
        {
            [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new
            {
                proxyMode = "explicit", proxyUrl = server.Proxy, proxyUsername = user,
                caBundle = server.Bundle, connectTimeoutMs = 5000, requestTimeoutMs = 10000
            }),
            [SuperExtensionsSettingKeys.ProxyPassword] = "asset:FixtureProxy"
        }, credentials: new() { ["FixtureProxy"] = secret });
        var transport = OutboundHttp.Resolve(settings);
        var result = await transport.CheckAsync(server.Endpoint);

        Assert.True(server.Challenges > 0);
        if (accepted)
        {
            AssertSuccess(result);
            Assert.True(server.AuthenticatedTunnels > 0);
            Assert.Equal("HEAD", server.Method);
        }
        else
        {
            Assert.False(result.Reachable);
            Assert.Equal(ConnectivityStage.Proxy, result.Stage);
            // .NET 8 only includes the CONNECT status in the localized exception message.
            Assert.Equal<int?>(Environment.Version.Major >= 9 ? 407 : null, result.StatusCode);
            Assert.Equal(0, server.AuthenticatedTunnels);
            Assert.Null(server.Method);
        }
        Assert.False(server.OriginReceivedCredentials);
        var log = ((RecordingExecutorRuntime)runtime).Messages;
        Assert.Contains(log, line => line.Contains(SuperExtensionsSettingKeys.ProxyPassword) && line.Contains("Asset"));
        Assert.All(log.Append(result.ToString()!), line =>
        {
            Assert.DoesNotContain(password, line);
            Assert.DoesNotContain(encoded, line);
            Assert.DoesNotContain("FixtureProxy", line);
        });
    }

    [Fact]
    public async Task ExactHostBypassConnectsDirectlyToTheTlsListener()
    {
        await using var server = new OutboundTestServer();
        // The listener accepts only TLS. A plaintext CONNECT to the same port would fail.
        var transport = OutboundHttp.Resolve(Settings(new
        {
            proxyMode = "explicit", proxyUrl = server.Proxy, bypass = new[] { server.Endpoint.Host },
            caBundle = server.Bundle, requestTimeoutMs = 10000
        }));

        AssertSuccess(await transport.CheckAsync(server.Endpoint));
        Assert.Equal("HEAD", server.Method);
        Assert.False(server.OriginReceivedCredentials);
    }

    private static RunConfiguration Settings(object profile) =>
        new(inputs: new() { [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(profile) });

    private static void AssertSuccess(ConnectivityResult result)
    {
        Assert.True(result.Reachable);
        Assert.Equal(ConnectivityStage.Http, result.Stage);
        Assert.Equal(204, result.StatusCode);
    }

    private static void AssertTlsFailure(ConnectivityResult result)
    {
        Assert.False(result.Reachable);
        Assert.Equal(ConnectivityStage.Tls, result.Stage);
        Assert.Null(result.StatusCode);
    }
}
