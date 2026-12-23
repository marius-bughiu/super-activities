using System.Reflection;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class OutboundSettingsTests
{
    private const string Http = SuperExtensionsSettingKeys.OutboundHttp;
    private const string Password = SuperExtensionsSettingKeys.ProxyPassword;
    private const string Secret = "synthetic-secret";
    private const string Auth = """
        {"proxyMode":"explicit","proxyUrl":"http://proxy.example:3128","proxyUsername":"service"}
        """;
    private const string Thumbprint = "0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public void MissingSettingsUseThePlatformDefaultsAndBoundedTimeouts()
    {
        var settings = OutboundSettings.Read(null);
        Assert.Equal("system", settings.ProxyMode);
        Assert.Null(settings.ProxyUrl);
        Assert.Null(settings.ProxyUsername);
        Assert.Null(settings.ProxyPassword);
        Assert.Empty(settings.Bypass);
        Assert.Null(settings.CaBundle);
        Assert.Null(settings.ClientCertificate);
        Assert.Equal(StoreLocation.CurrentUser, settings.StoreLocation);
        Assert.Equal(SslProtocols.None, settings.Protocols);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.ConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(100), settings.RequestTimeout);
        Assert.Equal("SUPER_EXTENSIONS_OUTBOUND_HTTP", RunConfiguration.Variable(Http));
        Assert.Equal("SUPER_EXTENSIONS_PROXY_PASSWORD", RunConfiguration.Variable(Password));
    }

    [Theory]
    [InlineData("", "system")]
    [InlineData("  ", "system")]
    [InlineData("{}", "system")]
    [InlineData("""{"proxyMode":"system","minimumTls":"system"}""", "system")]
    [InlineData("""{"proxyMode":"none"}""", "none")]
    [InlineData("""{"proxyMode":"explicit","proxyUrl":"http://[::1]:8080/"}""", "explicit")]
    public void UnauthenticatedRoutesNeverReadTheCredential(string json, string mode)
    {
        var provider = new Provider(_ => throw new InvalidOperationException(Secret));
        var run = new RunConfiguration(new DictionarySettingsReader(new() { [Http] = json, [Password] = "asset:Unused" }),
            provider: provider);
        var settings = OutboundSettings.Read(run);
        Assert.Equal(mode, settings.ProxyMode);
        Assert.Null(settings.ProxyPassword);
        Assert.Equal(0, provider.Calls);
        Assert.Empty(OutboundSettings.Validate(json));
    }

    [Fact]
    public void FileCertificateAndBypassSettingsAreNormalizedWithoutOpeningFiles()
    {
        var path = Path.GetFullPath("test-ca.pem");
        var json = JsonSerializer.Serialize(new
        {
            proxyUrl = "http://Proxy.Example:8080/",
            bypass = new[] { "LOCALHOST", "*.Internal.Example", "192.0.2.1", "2001:DB8::1" },
            proxyMode = "explicit", caBundle = path, clientCertificate = Thumbprint, storeLocation = "LocalMachine",
            minimumTls = "1.2", connectTimeoutMs = 1, requestTimeoutMs = 600_000
        });
        var settings = OutboundSettings.Read(Reader(json));
        Assert.Equal(new Uri("http://proxy.example:8080"), settings.ProxyUrl);
        Assert.Equal(new[] { "*.internal.example", "192.0.2.1", "2001:db8::1", "localhost" }, settings.Bypass);
        Assert.Equal(path, settings.CaBundle);
        Assert.Equal(Thumbprint.ToUpperInvariant(), settings.ClientCertificate);
        Assert.Equal(StoreLocation.LocalMachine, settings.StoreLocation);
        Assert.Equal(SslProtocols.Tls12 | SslProtocols.Tls13, settings.Protocols);
        Assert.Equal(TimeSpan.FromMilliseconds(1), settings.ConnectTimeout);
        Assert.Equal(TimeSpan.FromMinutes(10), settings.RequestTimeout);
        Assert.Empty(OutboundSettings.Validate(json));
    }

    [Fact]
    public void ExplicitBypassMatchesWholeHostsAndWildcardSubdomainsOnly()
    {
        var profile = OutboundHttp.Resolve(Reader(WithBypass(["*.internal.example", "exact.example", "2001:db8::1"])));
        Assert.False(profile.UsesProxy(new Uri("https://deep.Service.Internal.Example./")));
        Assert.False(profile.UsesProxy(new Uri("https://exact.example:8443/")));
        Assert.False(profile.UsesProxy(new Uri("https://[2001:db8::1]/")));
        Assert.True(profile.UsesProxy(new Uri("https://internal.example/")));
        Assert.True(profile.UsesProxy(new Uri("https://notinternal.example/")));
        Assert.True(profile.UsesProxy(new Uri("https://a.internal.example.com/")));
        Assert.True(profile.UsesProxy(new Uri("https://child.exact.example/")));
        Assert.True(profile.UsesProxy(new Uri("https://localhost/")));
    }

    [Fact]
    public void PrecedenceAndAssetExpansionUseTheExistingResolver()
    {
        var machine = new Dictionary<string, string> { [Http] = """{"proxyMode":"none"}""" };
        var inputs = new Dictionary<string, string> { [Http] = "asset:Route", ["Route"] = """{"minimumTls":"1.3"}""" };
        var project = Reader(Auth);
        var run = new RunConfiguration(project, inputs: inputs, machine: () => machine);
        Assert.Equal(SslProtocols.Tls13, OutboundSettings.Read(run).Protocols);
        Assert.Equal("Asset", Assert.Single(run.Sources()));
        var fromEnvironment = new RunConfiguration(project, inputs: inputs, machine: () => machine,
            environment: key => key == RunConfiguration.Variable(Http) ? "{}" : null);
        Assert.Equal(SslProtocols.None, OutboundSettings.Read(fromEnvironment).Protocols);
        Assert.Equal("Environment", Assert.Single(fromEnvironment.Sources()));
        Assert.Equal("none", OutboundSettings.Read(new RunConfiguration(project, machine: () => machine)).ProxyMode);
        Assert.Empty(OutboundSettings.Validate("asset:Route"));
    }

    [Fact]
    public void AuthenticatedProxyResolvesItsAssetOnceAndReportsOnlySources()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var provider = new Provider(name => name == "ProxyAsset" ? Secret : null);
        var run = new RunConfiguration(Reader(Auth), runtime, provider: provider,
            environment: key => key == RunConfiguration.Variable(Password) ? "asset:ProxyAsset" : null);
        var settings = OutboundSettings.Read(run);
        Assert.Equal("service", settings.ProxyUsername);
        Assert.Equal(Secret, settings.ProxyPassword);
        Assert.Equal(Secret, OutboundSettings.Read(run).ProxyPassword);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(new[] { "Asset", "Project" }, run.Sources());
        Assert.DoesNotContain(Secret, run.Scrub($"failed for {Secret}"));
        Assert.DoesNotContain(Secret, settings.ToString()!);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(settings));
        var messages = ((RecordingExecutorRuntime)runtime).Messages;
        Assert.NotEmpty(messages);
        Assert.All(messages, line =>
        {
            Assert.DoesNotContain(Secret, line);
            Assert.DoesNotContain("ProxyAsset", line);
            Assert.DoesNotContain("proxy.example", line);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SecureWorkflowInputCanSupplyADirectCredentialOrANamedAsset(bool named)
    {
        using var secret = new SecureString();
        foreach (var c in Secret) secret.AppendChar(c);
        var run = new RunConfiguration(Reader(Auth), credentials: new() { [named ? "Account" : Password] = secret },
            inputs: named ? new() { [Password] = "asset:Account" } : null);
        Assert.Equal(Secret, OutboundSettings.Read(run).ProxyPassword);
        Assert.Contains(named ? "Asset" : "Workflow", run.Sources());
    }

    [Fact]
    public void PlaintextCredentialsAndMissingBindingsFailClosed()
    {
        var reader = new DictionarySettingsReader(new() { [Http] = Auth, [Password] = Secret });
        var project = new RunConfiguration(reader);
        Assert.False(project.TryGetValue(Password, out string _));
        Rejected(project);
        Rejected(new RunConfiguration(Reader(Auth)));
        Rejected(new RunConfiguration(Reader(Auth), inputs: new() { [Password] = Secret }));
        Rejected(new RunConfiguration(Reader(Auth), machine: () => new Dictionary<string, string> { [Password] = Secret }));
        Rejected(new RunConfiguration(Reader(Auth), inputs: new() { [Password] = "asset:Plain", ["Plain"] = Secret }));
        Rejected(new RunConfiguration(Reader(Auth), inputs: new() { [Password] = "asset:Missing" }));
        Rejected(new RunConfiguration(Reader(Auth), inputs: new() { [Password] = "asset:Empty" }, provider: new Provider(_ => "")));
        Rejected(new RunConfiguration(Reader(Auth), inputs: new() { [Password] = "asset:Throw" },
            provider: new Provider(_ => throw new InvalidOperationException(Secret))));
        Rejected(new RunConfiguration(Reader(Auth), environment: key => key == RunConfiguration.Variable(Password) ? Secret : null));
    }

    [Fact]
    public void DisabledOrRejectedConfigurationDoesNotConsultThePasswordProvider()
    {
        var provider = new Provider(_ => Secret);
        var reader = new DictionarySettingsReader(new() { [Http] = Auth, [Password] = "asset:Proxy" });
        Rejected(new RunConfiguration(reader, environment: name => name == "SUPER_DISABLED" ? "true" : null, provider: provider));
        var denied = new RunConfiguration(reader, provider: provider, policy: new Reject());
        Rejected(denied);
        Assert.True(denied.Failed);
        Assert.Equal(0, provider.Calls);
    }

    [Theory]
    [InlineData("{synthetic-secret")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("asset:")]
    [InlineData("""{"proxyMode":null}""")]
    [InlineData("""{"ProxyMode":"system"}""")]
    [InlineData("""{"proxyMode":"system","proxyMode":"none"}""")]
    [InlineData("""{"proxyPassword":"synthetic-secret"}""")]
    [InlineData("""{"proxyMode":"other"}""")]
    [InlineData("""{"proxyMode":"explicit"}""")]
    [InlineData("""{"proxyMode":"none","proxyUrl":"http://example.test"}""")]
    [InlineData("""{"proxyUsername":"service"}""")]
    [InlineData("""{"proxyMode":"explicit","proxyUrl":"http://proxy","proxyUsername":" "}""")]
    [InlineData("""{"proxyMode":"explicit","proxyUrl":"http://proxy","proxyUsername":"name:synthetic-secret"}""")]
    [InlineData("""{"bypass":[]}""")]
    [InlineData("""{"caBundle":"../synthetic-secret.pem"}""")]
    [InlineData("""{"storeLocation":"CurrentUser"}""")]
    [InlineData("""{"clientCertificate":"1234"}""")]
    [InlineData("""{"clientCertificate":"0123456789abcdef0123456789abcdef0123456g"}""")]
    [InlineData("""{"clientCertificate":"0123456789abcdef0123456789abcdef01234567","storeLocation":"2"}""")]
    [InlineData("""{"minimumTls":"1.1"}""")]
    [InlineData("""{"minimumTls":1.2}""")]
    [InlineData("""{"connectTimeoutMs":0}""")]
    [InlineData("""{"requestTimeoutMs":600001}""")]
    [InlineData("""{"requestTimeoutMs":1.5}""")]
    public void InvalidJsonOrConflictingFieldsNeverExposeInput(string json) => Invalid(json);

    [Theory]
    [InlineData("https://proxy.example")]
    [InlineData("http://user:synthetic-secret@proxy.example")]
    [InlineData("http://@proxy.example")]
    [InlineData("http://proxy.example/../")]
    [InlineData("http://proxy.example/path")]
    [InlineData("http://proxy.example?")]
    [InlineData("http://proxy.example#synthetic-secret")]
    [InlineData("http://127.1")]
    [InlineData("http://proxy.example:0")]
    [InlineData("http://proxy.example:65536")]
    [InlineData("proxy.example:8080")]
    public void ProxyMustBeAnAbsoluteHttpAuthority(string url) =>
        Invalid(JsonSerializer.Serialize(new { proxyMode = "explicit", proxyUrl = url }));

    [Theory]
    [InlineData("*")]
    [InlineData(".*example")]
    [InlineData("*.192.0.2.1")]
    [InlineData("web*.example")]
    [InlineData("127.1")]
    [InlineData("192.0.2.0/24")]
    [InlineData("[::1]")]
    [InlineData("fe80::1%12")]
    [InlineData("internal:80")]
    [InlineData("-invalid.example")]
    [InlineData("malformed..name")]
    [InlineData("exämple.com")]
    [InlineData("also.example\n")]
    [InlineData("ALSO.EXAMPLE")]
    public void RejectsAmbiguousOrDuplicateBypassPatterns(string pattern) =>
        Invalid(WithBypass(new[] { "also.example", pattern }));

    [Fact]
    public void LimitsConfigurationSizeAndHostCount()
    {
        Invalid(new string(' ', 16_385));
        Invalid(JsonSerializer.Serialize(new { proxyMode = "explicit", proxyUrl = "http://proxy", proxyUsername = new string('a', 257) }));
        Invalid(WithBypass(new[] { new string('a', 64) + ".example" }));
        var hosts = Enumerable.Range(0, 65).Select(index => $"server-{index}.example").ToArray();
        Assert.Equal(64, OutboundSettings.Read(Reader(WithBypass(hosts[..64]))).Bypass.Length);
        Invalid(WithBypass(hosts));
    }

    private static string WithBypass(string[] bypass) =>
        JsonSerializer.Serialize(new { proxyMode = "explicit", proxyUrl = "http://proxy.example", bypass });

    private static DictionarySettingsReader Reader(string json) => new(new() { [Http] = json });

    private static void Invalid(string json)
    {
        var error = OutboundSettings.Validate(json);
        Assert.NotEmpty(error);
        Assert.DoesNotContain(Secret, error);
        Rejected(new RunConfiguration(Reader(json)));
    }

    private static void Rejected(RunConfiguration run)
    {
        var error = Assert.Throws<ArgumentException>(() => OutboundSettings.Read(run));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Secret, error.ToString());
    }

    private sealed class Provider(Func<string, string?> read) : IConfigurationAssetProvider
    {
        internal int Calls { get; private set; }
        public string? GetValue(string name)
        {
            Calls++;
            return read(name);
        }
    }

    private sealed class Reject : IConfigurationPolicy
    {
        public bool Allows(string key, ConfigurationValue value) => false;
    }
}
#pragma warning restore SUPEREXP001
