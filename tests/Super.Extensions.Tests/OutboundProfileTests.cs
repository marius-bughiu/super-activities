using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class OutboundProfileTests
{
    private const string Secret = "synthetic-password";

    [Fact]
    public void StudioSettingLiteralsMatchThePortableResolver()
    {
        Assert.Equal(SuperExtensionsSettingKeys.OutboundHttp, HttpProfile.SettingsKey);
        Assert.Equal(SuperExtensionsSettingKeys.ProxyPassword, HttpProfile.ProxyPasswordKey);
    }

    [Fact]
    public void PortableFactoryHasNoWorkflowOrUiPathDependency()
    {
        var core = typeof(HttpProfile).Assembly;
        Assert.Equal("Super.Extensions.Core", core.GetName().Name);
        var references = core.GetReferencedAssemblies().Select(assembly => assembly.Name!).ToArray();
        Assert.Contains("Super.Extensions.Abstractions", references);
        Assert.DoesNotContain(references, name => name is "Super.Extensions" or "System.Activities" or "CoreWf" ||
            name.StartsWith("UiPath.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StandaloneAndWorkflowBindingsShareTheSameTrustAndTimeouts()
    {
        await using var server = new OutboundTestServer();
        var json = JsonSerializer.Serialize(new
        {
            proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = 10000
        });
        var resolver = new Standalone(json);
        var profile = HttpProfile.Resolve(resolver);
        Assert.Equal(0, resolver.PasswordReads);
        var workflow = OutboundHttp.Resolve(Run(json));
        Assert.Same(profile, workflow.Profile);
        Assert.Same(workflow, OutboundHttp.Resolve(Run(json)));

        using var client = profile.CreateClient();
        using var identity = profile.CreateIdentityClient();
        Assert.Equal(TimeSpan.FromSeconds(10), client.Timeout);
        Assert.Equal(client.Timeout, identity.Timeout);
        using var result = await client.GetAsync(server.Endpoint);
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        using var token = await identity.GetAsync(server.Endpoint);
        Assert.Equal(HttpStatusCode.NoContent, token.StatusCode);
    }

    [Fact]
    public async Task EnvironmentPasswordIsAcceptedOnlyOutsideWorkflowsEvenWhenTheProfileIsCached()
    {
        var encoded = Convert.ToBase64String(Encoding.ASCII.GetBytes("fixture:" + Secret));
        await using var server = new OutboundTestServer(proxyAuthorization: "Basic " + encoded);
        var json = JsonSerializer.Serialize(new
        {
            proxyMode = "explicit", proxyUrl = server.Proxy, proxyUsername = "fixture",
            caBundle = server.Bundle, requestTimeoutMs = 10000
        });
        var resolver = new Standalone(json, new(Secret, ConfigurationSource.Environment));
        var profile = HttpProfile.Resolve(resolver);
        Assert.Equal(1, resolver.PasswordReads);
        using var client = profile.CreateClient();
        using var response = await client.GetAsync(server.Endpoint);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(server.AuthenticatedTunnels > 0);
        Assert.False(server.OriginReceivedCredentials);

        var rotated = HttpProfile.Resolve(new Standalone(json, new("replacement", ConfigurationSource.Environment)));
        Assert.NotSame(profile, rotated);
        Assert.Equal(profile.StoragePartition, rotated.StoragePartition);
        var denied = Run(json);
        Assert.Throws<ArgumentException>(() => OutboundHttp.Resolve(denied));
        Assert.Throws<ArgumentException>(() => HttpProfile.Resolve(denied));
        using var password = SafeCaptureTests.SecureText(Secret);
        var secure = new RunConfiguration(inputs: new() { [HttpProfile.SettingsKey] = json },
            credentials: new() { [HttpProfile.ProxyPasswordKey] = password }, environment: _ => null);
        Assert.Same(profile, OutboundHttp.Resolve(secure).Profile);
        Assert.Same(profile, HttpProfile.Resolve(secure));
    }

    [Fact]
    public void PortableClientsRespectWorkflowInvalidationAfterAnEarlierSuccessfulLookup()
    {
        var settings = new RunConfiguration(inputs: new() { ["Example.Other"] = "asset:Missing" });
        IConfigurationResolver resolver = settings;
        Assert.Same(OutboundHttp.Resolve(settings).Profile, HttpProfile.Resolve(resolver));
        Assert.Throws<ConfigurationFailure>(() => resolver.Resolve("Example.Other"));
        Assert.Throws<ConfigurationFailure>(() => HttpProfile.Resolve(resolver));
    }

    [Theory]
    [InlineData(ConfigurationSource.Project, Secret)]
    [InlineData(ConfigurationSource.Machine, Secret)]
    [InlineData(ConfigurationSource.Workflow, Secret)]
    [InlineData(ConfigurationSource.Asset, Secret)]
    [InlineData(ConfigurationSource.Environment, " ")]
    [InlineData(ConfigurationSource.Environment, "  Asset:synthetic-password")]
    public void StandaloneRejectsInvalidPasswordBindingsWithoutEchoingTheValue(ConfigurationSource origin, string value)
    {
        const string json = """{"proxyMode":"explicit","proxyUrl":"http://proxy.example","proxyUsername":"fixture"}""";
        var error = Assert.Throws<ArgumentException>(() =>
            HttpProfile.Resolve(new Standalone(json, new(value, origin))));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Secret, error.ToString());
    }

    private static RunConfiguration Run(string json) => new(inputs: new() { [HttpProfile.SettingsKey] = json },
        environment: key => key == "SUPER_EXTENSIONS_PROXY_PASSWORD" ? Secret : null);

    private sealed class Standalone(string json, ConfigurationValue? password = null) : IConfigurationResolver
    {
        internal int PasswordReads { get; private set; }

        public ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null)
        {
            if (key == SuperExtensionsSettingKeys.OutboundHttp && !secret)
                return new(json, ConfigurationSource.Environment);
            if (key != SuperExtensionsSettingKeys.ProxyPassword || !secret) throw new InvalidOperationException();
            PasswordReads++;
            return password;
        }
    }
}
#pragma warning restore SUPEREXP001
