using Super.Extensions;
using Super.Orchestrator;
using Xunit;

namespace Super.Cli.Tests;

#pragma warning disable SUPEREXP001
public sealed class JobsEnvironmentTests
{
    [Theory]
    [InlineData("Super.Orchestrator.ClientId", "SUPER_ORCHESTRATOR_CLIENT_ID", false)]
    [InlineData("Super.Orchestrator.ClientSecret", "SUPER_ORCHESTRATOR_CLIENT_SECRET", true)]
    [InlineData("Super.Orchestrator.PersonalAccessToken", "SUPER_ORCHESTRATOR_PAT", true)]
    [InlineData("Super.Extensions.OutboundHttp", "SUPER_EXTENSIONS_OUTBOUND_HTTP", false)]
    [InlineData("Super.Extensions.ProxyPassword", "SUPER_EXTENSIONS_PROXY_PASSWORD", true)]
    public void ReadsOnlyTheNamedProcessVariableAndKeepsValuesOutOfDiagnostics(string key, string name, bool secret)
    {
        var requests = new List<string>();
        var settings = new JobsEnvironment(variable =>
        {
            requests.Add(variable);
            return "sensitive";
        });
        var value = Assert.IsType<ConfigurationValue>(settings.Resolve(key, secret, name));
        Assert.Equal(ConfigurationSource.Environment, value.Source);
        Assert.Equal("sensitive", value.GetValue());
        Assert.DoesNotContain("sensitive", value.ToString());
        Assert.Null(settings.Resolve(key, secret, "UNRELATED_VARIABLE"));
        Assert.Null(settings.Resolve("Unknown", secret, name));
        if (secret) Assert.Null(settings.Resolve(key));
        Assert.Equal(name, Assert.Single(requests));
    }

    [Fact]
    public void NoProjectAssetOrCredentialFallbackIsAvailable()
    {
        const string key = "Super.Orchestrator.PersonalAccessToken";
        Assert.Null(new JobsEnvironment(_ => null).Resolve(key, secret: true));
        Assert.Null(new JobsEnvironment(_ => " ").Resolve(key, secret: true));
        var settings = new JobsEnvironment(_ => "  ASSET:private-name");
        var error = Assert.Throws<InvalidOperationException>(() => settings.Resolve(key, secret: true));
        Assert.DoesNotContain("private-name", error.ToString());
    }

    [Theory]
    [InlineData("OR.Default")]
    [InlineData(null)]
    public void RealClientBindingReadsOnlyTheSelectedCredentialsAndProxyProfile(string? scope)
    {
        var command = new JobsCommand(OrchestratorDeployment.Cloud("org", "ops"), OrchestratorFolder.ById(1), scope, 100);
        var names = new List<string>();
        var settings = new JobsEnvironment(name =>
        {
            names.Add(name);
            return name == "SUPER_EXTENSIONS_OUTBOUND_HTTP"
                ? """{"proxyMode":"explicit","proxyUrl":"http://proxy.example:8080","proxyUsername":"operator"}"""
                : "synthetic-credential";
        });
        using var client = command.Bind(settings);
        string[] auth = scope == null ? ["SUPER_ORCHESTRATOR_PAT"] :
            ["SUPER_ORCHESTRATOR_CLIENT_ID", "SUPER_ORCHESTRATOR_CLIENT_SECRET"];
        string[] expected = ["SUPER_EXTENSIONS_OUTBOUND_HTTP", "SUPER_EXTENSIONS_PROXY_PASSWORD", .. auth];
        Assert.Equal(expected.Order(), names.Order());
        var invalid = new JobsEnvironment(name => name == "SUPER_EXTENSIONS_OUTBOUND_HTTP" ? null : "asset:synthetic-private-value");
        var failure = Assert.Throws<OrchestratorException>(() => command.Bind(invalid));
        Assert.DoesNotContain("synthetic-private-value", failure.ToString());
    }
}
#pragma warning restore SUPEREXP001
