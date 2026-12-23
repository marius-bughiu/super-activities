using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Reflection;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class OAuthWorkflowTests : IDisposable
{
    private const string HttpSettings = "SUPER_EXTENSIONS_OUTBOUND_HTTP";
    private const string Secret = "synthetic-client-secret";
    private const string Success = """{"access_token":"synthetic-access","refresh_token":"synthetic-refresh","token_type":"Bearer","expires_in":3600,"scope":"read"}""";
    private readonly string? _previous = Environment.GetEnvironmentVariable(HttpSettings);

    public OAuthWorkflowTests()
    {
        OAuthCache.Shared.Clear(false);
        Environment.SetEnvironmentVariable(HttpSettings, """{"proxyMode":"none"}""");
    }

    public void Dispose()
    {
        OAuthCache.Shared.Clear(false);
        Environment.SetEnvironmentVariable(HttpSettings, _previous);
    }

    private static void Trust(OutboundTestServer server) =>
        Environment.SetEnvironmentVariable(HttpSettings, JsonSerializer.Serialize(
            new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = 10000 }));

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
        await using var server = new OutboundTestServer
        {
            Reply = (_, _, token) =>
            {
                started.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            }
        };
        Trust(server);
        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(Request(server)) { Completed = args => completed.TrySetResult(args.CompletionState) };
        app.Run();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        app.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
    }
}
