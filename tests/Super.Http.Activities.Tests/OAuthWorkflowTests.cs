using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Reflection;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class OAuthWorkflowTests : IDisposable
{
    private const string HttpSettings = "SUPER_EXTENSIONS_OUTBOUND_HTTP";
    private const string DisableSwitch = "SUPER_DISABLED";
    private const string DisabledExtensions = "SUPER_DISABLED_EXTENSIONS";
    private const string Secret = "synthetic-client-secret";
    private const string Success = """{"access_token":"synthetic-access","refresh_token":"synthetic-refresh","token_type":"Bearer","expires_in":3600,"scope":"read"}""";
    private readonly Dictionary<string, string?> _previous = new[] { HttpSettings, DisableSwitch, DisabledExtensions }
        .ToDictionary(name => name, Environment.GetEnvironmentVariable);

    public OAuthWorkflowTests()
    {
        OAuthCache.Shared.Clear(false);
        Environment.SetEnvironmentVariable(HttpSettings, """{"proxyMode":"none"}""");
    }

    public void Dispose()
    {
        OAuthCache.Shared.Clear(false);
        foreach (var (name, value) in _previous) Environment.SetEnvironmentVariable(name, value);
    }

    private static void Trust(OutboundTestServer server, int timeout = 10000) =>
        Environment.SetEnvironmentVariable(HttpSettings, JsonSerializer.Serialize(
            new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = timeout }));

    private static GetOAuthToken Request(OutboundTestServer server, bool expose = false) => new()
    {
        TokenEndpoint = server.Endpoint.AbsoluteUri,
        ClientId = "fixture",
        Authentication = OAuthClientAuthentication.ClientSecretPost,
        ClientSecret = new InArgument<SecureString>(_ => Secure(Secret)),
        Scopes = "read write",
        ExposeBearerToken = expose
    };

    private static SecureString Secure(string text)
    {
        var result = new SecureString();
        foreach (char c in text) result.AppendChar(c);
        return result;
    }

    private static IDictionary<string, object> Invoke(Activity step) => WorkflowInvoker.Invoke(step, TimeSpan.FromSeconds(15));

    [Fact]
    public async Task ReusesOnlyAuthenticatedMatchesAndClearForcesAnotherRequest()
    {
        var replies = new OutboundTestServer.Replies((200, Success), (200, Success), (200, Success));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        var now = DateTimeOffset.UtcNow;
        var first = Invoke(Request(server));
        var second = Invoke(Request(server, expose: true));
        Assert.Equal("POST", server.Method);
        var sent = Assert.Single(replies.Requests);
        Assert.Contains("client_secret=" + Secret, sent.Body);
        Assert.Equal("read", first["GrantedScopes"]);
        Assert.Equal("", first["BearerToken"]);
        Assert.Equal("synthetic-access", second["BearerToken"]);
        using var access = Assert.IsType<SecureString>(first["AccessToken"]);
        using var refresh = Assert.IsType<SecureString>(first["UpdatedRefreshToken"]);
        Assert.True(access.IsReadOnly());
        Assert.True(refresh.IsReadOnly());
        Assert.Equal("synthetic-access", new NetworkCredential("", access).Password);
        Assert.Equal("synthetic-refresh", new NetworkCredential("", refresh).Password);
        Assert.NotSame(access, second["AccessToken"]);
        Assert.InRange(Assert.IsType<DateTimeOffset>(first["ExpiresAt"]), now.AddHours(1), DateTimeOffset.UtcNow.AddHours(1));
        Assert.Equal(first["ExpiresAt"], second["ExpiresAt"]);

        var rotated = Request(server);
        rotated.ClientSecret = new InArgument<SecureString>(_ => Secure("rotated"));
        Invoke(rotated);
        Assert.Equal(2, replies.Requests.Count);
        Assert.True(Assert.IsType<bool>(Invoke(new ClearTokenCache())["Cleared"]));
        Invoke(Request(server));
        Assert.Equal(3, replies.Requests.Count);
    }

    [Fact]
    public async Task NearExpiryAndInvalidGrantNeverReturnAStaleToken()
    {
        var replies = new OutboundTestServer.Replies(
            (200, Success.Replace("3600", "30")),
            (400, """{"error":"invalid_grant","error_description":"synthetic-error"}"""),
            (200, Success));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        Invoke(Request(server));
        var error = Assert.Throws<OAuthFailure>(() => Invoke(Request(server)));
        Assert.Contains("invalid_grant", error.Message);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(error.InnerException);
        Invoke(Request(server));
        Assert.Equal(3, replies.Requests.Count);
    }

    [Fact]
    public async Task PassingTheNewRefreshTokenToTheNextCallSendsOneRequest()
    {
        var replies = new OutboundTestServer.Replies((200, Success));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        SecureString stored = Secure("synthetic-initial");
        for (int call = 0; call < 3; call++)
        {
            var output = Invoke(new GetOAuthToken
            {
                TokenEndpoint = server.Endpoint.AbsoluteUri,
                ClientId = "fixture",
                Grant = OAuthGrant.RefreshToken,
                Authentication = OAuthClientAuthentication.None,
                RefreshToken = new InArgument<SecureString>(_ => stored)
            });
            stored = Assert.IsType<SecureString>(output["UpdatedRefreshToken"]);
            Assert.Equal("synthetic-refresh", new NetworkCredential("", stored).Password);
        }
        Assert.Contains("refresh_token=synthetic-initial", Assert.Single(replies.Requests).Body);
    }

    // Super knows the outputs of its own activity as secrets. The scopes are ordinary data.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTokenIsMaskedInLaterTelemetry(bool secure)
    {
        var replies = new OutboundTestServer.Replies((200, Success.Replace("\"read\"", "\"orders.read.all\"")));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        Variable<string> token = new(), scopes = new();
        var request = Request(server, expose: true);
        (request.BearerToken, request.GrantedScopes) = (token, scopes);
        if (!secure) request.AccessToken = null;
        var root = new Sequence
        {
            Variables = { token, scopes },
            Activities = { request, new WriteLine { Text = new(context => $"?access={token.Get(context)}&scope={scopes.Get(context)}") } }
        };
        var texts = new Texts();
        new WorkflowInvoker(root).UseSuperExtensions(root, [texts], captureArguments: true).Invoke(TimeSpan.FromSeconds(15));
        // The runtime creates an output that the workflow leaves out. So the secure form, which Super looks for, always exists.
        Assert.NotNull(request.AccessToken);
        Assert.Contains("?access=[redacted:secret]&scope=orders.read.all", texts.Seen);
        Assert.DoesNotContain(texts.Seen, text => text.Contains("synthetic-access"));
    }

    private sealed class Texts : IActivityExtension
    {
        public string Name => "Texts";
        public bool CapturesArguments => true;
        internal List<string> Seen { get; } = [];
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => OnActivityClosed(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Seen.AddRange(context.Arguments.Values.OfType<string>());
    }

    [Fact]
    public async Task ATokenWithoutALifetimeIsReturnedWithAnUnsetExpiryAndRequestedAgain()
    {
        const string unlimited = """{"access_token":"00Dx!synthetic","token_type":"Bearer"}""";
        var replies = new OutboundTestServer.Replies((200, unlimited), (200, unlimited));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        for (int call = 1; call <= 2; call++)
        {
            var output = Invoke(Request(server));
            using var access = Assert.IsType<SecureString>(output["AccessToken"]);
            Assert.Equal("00Dx!synthetic", new NetworkCredential("", access).Password);
            Assert.Equal(DateTimeOffset.MinValue, output["ExpiresAt"]);
            Assert.Equal(call, replies.Requests.Count);
        }
    }

    [Theory]
    [InlineData("""{"proxyMode":"none","minimumTls":"9"}""", null)]
    [InlineData("""{"proxyMode":"none","caBundle":"/synthetic-missing/ca.pem"}""", null)]
    [InlineData(null, "true")]
    [InlineData(null, "synthetic-invalid")]
    public async Task UnavailableNetworkSettingsStopBeforeTheRequestAndNameTheirSource(string? profile, string? disabled)
    {
        await using var server = new OutboundTestServer();
        Trust(server);
        if (profile != null) Environment.SetEnvironmentVariable(HttpSettings, profile);
        Environment.SetEnvironmentVariable(DisableSwitch, disabled);
        var error = Assert.Throws<OAuthFailure>(() => Invoke(Request(server)));
        Assert.Contains("Super.Extensions.OutboundHttp", error.Message);
        Assert.Contains(DisableSwitch, error.Message);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task ExcludedExtensionsDoNotStopTokensAndADisabledRunCanStillClearTheCache()
    {
        var replies = new OutboundTestServer.Replies((200, Success), (200, Success));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        Environment.SetEnvironmentVariable(DisabledExtensions, "Example.Observer");
        Invoke(Request(server));
        Environment.SetEnvironmentVariable(DisableSwitch, "true");
        Assert.True(Assert.IsType<bool>(Invoke(new ClearTokenCache())["Cleared"]));
        Environment.SetEnvironmentVariable(DisableSwitch, null);
        Invoke(Request(server));
        Assert.Equal(2, replies.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoCredentialOrTokenCanReachSuperEvenWithArgumentAndOutputCapture(bool fail)
    {
        var replies = new OutboundTestServer.Replies(fail
            ? (401, """{"error":"invalid_client","error_description":"synthetic-error"}""") : (200, Success));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Trust(server);
        var token = Request(server, expose: true);
        token.ClientId = new InArgument<string>(_ => "synthetic-id");
        var root = new Sequence
        {
            Activities = { new WriteLine { Text = "public-control" }, token }
        };
        var observer = new Observer();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var settings = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: settings);
        invoker.Extensions.Add(runtime);
        var error = Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(15)));
        if (fail) Assert.Contains("invalid_client", Assert.IsType<OAuthFailure>(error).Message);
        else Assert.Null(error);
        Assert.Single(replies.Requests);
        Assert.Contains("public-control", observer.Entries);
        foreach (var value in observer.Entries.Concat(((RecordingExecutorRuntime)runtime).Messages))
            Assert.DoesNotContain("synthetic-", value);
        Assert.DoesNotContain("synthetic-", error?.ToString() ?? "");
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Capture";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public List<string> Entries { get; } = [];
        public void OnActivityStarted(ExtensionExecutionContext context) => Observe(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Observe(context);
        private void Observe(ExtensionExecutionContext context) =>
            Entries.AddRange(context.Arguments.Values.OfType<string>());
    }

    [Fact]
    public async Task MutualTlsAndSigningUseTheSelectedPfxOnTheActualTokenRequest()
    {
        var replies = new OutboundTestServer.Replies((200, Success));
        await using var server = new OutboundTestServer(requireClient: true) { Reply = replies.Send };
        Trust(server);
        using var certificate = server.IssueClient();
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, certificate.Export(X509ContentType.Pfx, "fixture-only"));
            var step = new GetOAuthToken
            {
                TokenEndpoint = server.Endpoint.AbsoluteUri,
                ClientId = "fixture",
                Authentication = OAuthClientAuthentication.PrivateKeyJwt,
                PfxPath = file,
                PfxPassword = new InArgument<SecureString>(_ => Secure("fixture-only")),
                UseMutualTls = true,
                KeyId = "fixture-key"
            };
            Invoke(step);
            Assert.Equal(certificate.Thumbprint, server.ClientThumbprint);
            var request = Assert.Single(replies.Requests);
            Assert.Contains("client_assertion=", request.Body);
            Assert.DoesNotContain("client_secret", request.Body);
            Assert.DoesNotContain("fixture-only", request.Body);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task RefusesUntrustedCertificatesAndHostMismatches()
    {
        await using var server = new OutboundTestServer(wrongHost: true);
        Trust(server);
        var error = Assert.Throws<OAuthFailure>(() => Invoke(Request(server)));
        Assert.Null(server.Method);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.DoesNotContain(server.Endpoint.AbsoluteUri, error.ToString());
    }

    [Fact]
    public async Task DeviceCodeIsRejectedBeforeNetworkAccessWithoutAnAttendedRuntime()
    {
        await using var server = new OutboundTestServer();
        Trust(server);
        var step = new GetOAuthToken
        {
            TokenEndpoint = server.Endpoint.AbsoluteUri,
            ClientId = "fixture",
            Grant = OAuthGrant.DeviceCode,
            DeviceAuthorizationEndpoint = server.Endpoint.AbsoluteUri,
            Authentication = OAuthClientAuthentication.None
        };
        var error = Assert.Throws<OAuthFailure>(() => Invoke(step));
        Assert.Contains("attended", error.Message);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task CancelStopsAnInFlightTokenRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, _, token) =>
            {
                started.TrySetResult();
                try { await stream.CopyToAsync(Stream.Null, token); }
                catch (IOException) { }
                disconnected.TrySetResult();
            }
        };
        // Outlast the test so that only cancellation can close the connection.
        Trust(server, timeout: 60000);
        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(Request(server)) { Completed = args => completed.TrySetResult(args.CompletionState) };
        app.Run();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        app.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
