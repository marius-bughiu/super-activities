using System.Activities;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Super.Orchestrator;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;
using static UiPath.Robot.Activities.Api.ExecutorFeatureKeys;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001
public sealed class OrchestratorRunTests
{
    private const string Scope = "OR.Jobs.Read OR.Assets.Read";
    private const string Private = "private-fixture-value";
    private const string Jobs = """
        {"@odata.count":1,"value":[{"Id":17,"Key":"d558bfc4-5d19-4107-8b05-2412cb505768","State":"Successful"}]}
        """;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyUsesSupportedOverloadsAndRefreshesOnUnauthorized(bool v3)
    {
        var responses = new Replies((401, "{}"), (200, Jobs), (200, """
            {"Name":"Testing","ValueType":"Text","StringValue":"fixture"}
            """));
        await using var server = new OutboundTestServer { Reply = responses.Send };
        var robot = Robot.Create(AccessProvider, v3 ? AccessProviderV3 : AccessProviderV2);
        robot.Settings = Settings(server);
        var resource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        robot.Provider.Resource = () => resource.Task;
        using var limit = new CancellationTokenSource(Limit);
        var pending = Open(robot, limit.Token);
        Assert.False(pending.IsCompleted);
        Assert.Equal(Scope, robot.Provider.ResourceScope);
        Assert.Equal(v3 ? limit.Token : (CancellationToken?)null, robot.Provider.ResourceToken);
        resource.SetResult(server.Endpoint.AbsoluteUri);
        using var client = await pending.WaitAsync(limit.Token);
        Assert.Empty(robot.Provider.Tokens);
        Assert.Empty(responses.Requests);

        var folder = OrchestratorFolder.ById(71);
        var jobs = await client.ListJobsAsync(folder, cancellationToken: limit.Token);
        Assert.Equal(1L, jobs.Count);
        Assert.Single(jobs.Jobs);
        var asset = await client.GetRobotAssetAsync(folder, 193, "Testing", limit.Token);
        Assert.Equal("fixture", asset.Value);
        Assert.Equal(new[] { false, true, false }, robot.Provider.Tokens.Select(call => call.Force));
        Assert.All(robot.Provider.Tokens, call =>
        {
            Assert.Equal(Scope, call.Scope);
            Assert.Equal(v3, call.Cancellation?.CanBeCanceled == true);
        });
        Assert.Equal(3, responses.Requests.Count);
        var first = responses.Requests[0].Headers;
        Assert.StartsWith("GET /probe/odata/Jobs?", first[0]);
        Assert.Contains("Authorization: Bearer first", first);
        Assert.Contains("Authorization: Bearer fresh", responses.Requests[1].Headers);
        Assert.Equal(first[0], responses.Requests[1].Headers[0]);
        Assert.StartsWith("GET /probe/odata/Assets/UiPath.Server.Configuration.OData.GetRobotAssetByRobotId(",
            responses.Requests[2].Headers[0]);
        Assert.All(responses.Requests, request => Assert.Contains(request.Headers,
            line => line.Equals("X-UIPATH-OrganizationUnitId: 71", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task UnsupportedRobotsAndBadBindingsNeverReadTheAccessProvider()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open(null));
        await Rejected(Robot.Create(AccessProviderV3));
        await Rejected(Robot.Create(AccessProvider));
        foreach (var feature in new[] { AccessProvider, AccessProviderV3, AccessProviderV2, ExecutorFeatureKeys.Settings })
        {
            var broken = Robot.Create(AccessProvider, AccessProviderV2);
            broken.ThrowOn = feature;
            await Rejected(broken);
        }
        var invalid = Robot.Create(AccessProvider, AccessProviderV3);
        invalid.Settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.OutboundHttp] = Private });
        await Rejected(invalid);
        var provider = Robot.Create(AccessProvider, AccessProviderV3);
        provider.ThrowOn = nameof(IExecutorRuntime.AccessProvider);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Open(provider));
        Sanitized(failure);
        Assert.True(provider.GetterRead);

        static async Task Rejected(Robot robot)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Open(robot));
            Sanitized(error);
            Assert.False(robot.GetterRead);
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1/private-fixture-value")]
    [InlineData("https://127.0.0.1/?private-fixture-value")]
    [InlineData("private-fixture-value")]
    [InlineData(null)]
    public async Task InvalidResourceOrProviderFailureNeverExposesTheAddressOrRequestsTokens(string? address)
    {
        var robot = Robot.Create(AccessProvider, AccessProviderV3);
        robot.Provider.Resource = () => address == null
            ? Task.FromException<string>(new OperationCanceledException(Private))
            : Task.FromResult(address);
        Sanitized(await Assert.ThrowsAsync<InvalidOperationException>(() => Open(robot)));
        Assert.Empty(robot.Provider.Tokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerCanStopWaitingIncludingWhenTheRobotIgnoresCancellation(bool v3)
    {
        var robot = Robot.Create(AccessProvider, v3 ? AccessProviderV3 : AccessProviderV2);
        var resource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        robot.Provider.Resource = () => resource.Task;
        using var caller = new CancellationTokenSource();
        var pending = Open(robot, caller.Token);
        Assert.True(robot.GetterRead);
        await caller.CancelAsync();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Limit));
        Sanitized(error);
        Assert.Equal(caller.Token, error.CancellationToken);
        resource.SetResult("https://127.0.0.1/");
        Assert.Empty(robot.Provider.Tokens);
    }

    [Fact]
    public async Task AlreadyCanceledRequestsSkipTheProviderAndFatalFailuresPropagate()
    {
        var robot = Robot.Create(AccessProvider, AccessProviderV3);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open(robot, new CancellationToken(true)));
        Assert.False(robot.GetterRead);
        var fatal = new OutOfMemoryException("synthetic fatal error");
        robot.Provider.Resource = () => Task.FromException<string>(fatal);
        Assert.Same(fatal, await Assert.ThrowsAsync<OutOfMemoryException>(() => Open(robot)));
    }

    [Fact]
    public async Task FailedTokenLookupDoesNotTryExternalApplicationCredentials()
    {
        await using var server = new OutboundTestServer();
        var robot = Robot.Create(AccessProvider, AccessProviderV3);
        robot.Settings = Settings(server);
        robot.Provider.Resource = () => Task.FromResult(server.Endpoint.AbsoluteUri);
        robot.Provider.TokenError = new InvalidOperationException(Private);
        var assets = new Assets();
        using var client = await Open(robot, assets: assets);
        Sanitized(await Assert.ThrowsAsync<OrchestratorException>(() => client.ListJobsAsync(OrchestratorFolder.ById(71))));
        Assert.Equal(0, assets.Reads);
        Assert.Null(server.Method);
    }

    [Fact]
    public void PortableFactoryUsesTheWorkflowProxyRulesWhenGivenAWorkflowResolver()
    {
        var deployment = OrchestratorDeployment.Standalone(new Uri("https://127.0.0.1/"));
        var route = new Dictionary<string, string>
        {
            [SuperExtensionsSettingKeys.OutboundHttp] =
                """{"proxyMode":"explicit","proxyUrl":"http://127.0.0.1:8080","proxyUsername":"service"}""",
            ["Super.Orchestrator.ClientId"] = "407d0ecd-775d-4c52-9826-e9d7cdb5c548"
        };
        using var secret = SafeCaptureTests.SecureText(Private);
        const string key = "Super.Orchestrator.ClientSecret";
        IConfigurationResolver secure = new RunConfiguration(inputs: route, environment: _ => null,
            credentials: new() { [key] = secret, [SuperExtensionsSettingKeys.ProxyPassword] = secret });
        using var accepted = OrchestratorClient.WithExternalApplication(deployment, secure, Scope);
        IConfigurationResolver denied = new RunConfiguration(inputs: route, credentials: new() { [key] = secret },
            environment: name => name == "SUPER_EXTENSIONS_PROXY_PASSWORD" ? Private : null);
        Sanitized(Assert.Throws<OrchestratorException>(() =>
            OrchestratorClient.WithExternalApplication(deployment, denied, Scope)));
    }

    [Fact]
    public async Task ExternalApplicationLookupFailureDoesNotExposeTheProviderException()
    {
        await using var server = new OutboundTestServer();
        var robot = Robot.Create(AccessProvider, AccessProviderV3);
        robot.Settings = Settings(server);
        var deployment = OrchestratorDeployment.Standalone(server.Endpoint);
        var assets = new Assets { Fail = true };
        var error = Assert.Throws<InvalidOperationException>(() => Invoke(robot, context =>
            SuperExtensions.OrchestratorWithExternalApplicationForRun(context, deployment, Scope), assets));
        Sanitized(error);
        Assert.Equal(1, assets.Reads);
        Assert.False(robot.GetterRead);
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task ExternalApplicationIsExplicitAndUsesTheRunCredentialAssetAndTrust()
    {
        var responses = new Replies((200, """{"access_token":"external","expires_in":3600}"""), (200, Jobs));
        await using var server = new OutboundTestServer { Reply = responses.Send };
        var robot = Robot.Create(AccessProvider, AccessProviderV3);
        robot.Settings = Settings(server);
        var assets = new Assets();
        var deployment = OrchestratorDeployment.Standalone(server.Endpoint);
        using var client = Invoke(robot, context =>
            SuperExtensions.OrchestratorWithExternalApplicationForRun(context, deployment, Scope), assets);
        using var limit = new CancellationTokenSource(Limit);
        var jobs = await client.ListJobsAsync(OrchestratorFolder.ById(71), cancellationToken: limit.Token);
        Assert.Single(jobs.Jobs);
        Assert.Equal(1, assets.Reads);
        Assert.False(robot.GetterRead);
        Assert.Equal(2, responses.Requests.Count);
        var token = responses.Requests[0];
        Assert.StartsWith("POST /probe/identity/connect/token ", token.Headers[0]);
        Assert.DoesNotContain(token.Headers, h => h.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("client_secret=" + Private, token.Body);
        Assert.Contains("scope=" + Scope, WebUtility.UrlDecode(token.Body));
        Assert.Contains("Authorization: Bearer external", responses.Requests[1].Headers);
        Assert.DoesNotContain(Private, string.Join(" ", robot.Messages));
    }

    private static DictionarySettingsReader Settings(OutboundTestServer server) => new(new()
    {
        [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new
        {
            caBundle = server.Bundle, proxyMode = "none", requestTimeoutMs = 10000
        }),
        ["Super.Orchestrator.ClientId"] = "407d0ecd-775d-4c52-9826-e9d7cdb5c548",
        ["Super.Orchestrator.ClientSecret"] = "asset:Application"
    });

    private static void Sanitized(Exception error)
    {
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Private, error.ToString());
    }

    private static Task<OrchestratorClient> Open(Robot? robot, CancellationToken token = default, Assets? assets = null) =>
        Invoke(robot, context => SuperExtensions.OrchestratorForRunAsync(context, Scope, token), assets);

    private static T Invoke<T>(Robot? robot, Func<ActivityContext, T> operation, Assets? assets)
    {
        T? result = default;
        var invoker = new WorkflowInvoker(new Capture(context => result = operation(context)));
        if (robot != null) invoker.Extensions.Add((IExecutorRuntime)robot);
        if (assets != null)
        {
            // Use an already-bound run with no access to the developer's application credentials.
            var state = new RunConfigurationState();
            state.Current = new RunConfiguration(robot?.Settings, (IExecutorRuntime?)robot,
                provider: assets, environment: _ => null, state: state);
            invoker.Extensions.Add(state);
        }
        invoker.Invoke(Limit);
        return result!;
    }

    private sealed class Capture(Action<ActivityContext> action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action(context);
    }

    private sealed class Assets : IConfigurationAssetProvider
    {
        internal int Reads { get; private set; }
        internal bool Fail { get; init; }
        public string? GetValue(string name)
        {
            Reads++;
            if (Fail) throw new InvalidOperationException(Private);
            return name == "Application" ? Private : null;
        }
    }

    public class Robot : RecordingExecutorRuntime
    {
        internal Access Provider { get; } = new();
        internal bool GetterRead { get; private set; }
        internal string? ThrowOn { get; set; }
        private readonly HashSet<string> _features = [];

        internal static Robot Create(params string[] features)
        {
            var robot = (Robot)DispatchProxy.Create<IExecutorRuntime, Robot>();
            robot._features.UnionWith(features);
            return robot;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
            {
                if (ThrowOn == key) throw new InvalidOperationException(Private);
                if (_features.Contains(key)) return true;
            }
            if (method?.Name == "get_" + nameof(IExecutorRuntime.AccessProvider))
            {
                GetterRead = true;
                if (ThrowOn == nameof(IExecutorRuntime.AccessProvider)) throw new InvalidOperationException(Private);
                return Provider;
            }
            return base.Invoke(method, args);
        }
    }

    internal sealed class Access : IAccessProvider
    {
        internal string? ResourceScope { get; private set; }
        internal CancellationToken? ResourceToken { get; private set; }
        internal Func<Task<string>> Resource { get; set; } = () => throw new InvalidOperationException(Private);
        internal Exception? TokenError { get; set; }
        internal List<(string Scope, bool Force, CancellationToken? Cancellation)> Tokens { get; } = [];

        public Task<string> GetResourceUrl(string scope, CancellationToken cancellationToken)
        {
            ResourceToken = cancellationToken;
            return GetResourceUrl(scope);
        }

        public Task<string> GetResourceUrl(string scope)
        {
            ResourceScope = scope;
            return Resource();
        }

        public Task<string> GetAccessToken(string scope, bool force, CancellationToken cancellationToken) =>
            Token(scope, force, cancellationToken);

        public Task<string> GetAccessToken(string scope, bool force) => Token(scope, force, null);

        private Task<string> Token(string scope, bool force, CancellationToken? token)
        {
            Tokens.Add((scope, force, token));
            if (TokenError != null) throw TokenError;
            return Task.FromResult(force ? "fresh" : "first");
        }
    }

    private sealed class Replies(params (int Code, string Json)[] responses)
    {
        internal List<(string[] Headers, string Body)> Requests { get; } = [];

        internal async Task Send(Stream stream, string[] headers, CancellationToken token)
        {
            var length = headers.FirstOrDefault(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var body = new byte[length == null ? 0 : int.Parse(length.Split(':')[1])];
            await stream.ReadExactlyAsync(body, token);
            Requests.Add((headers, Encoding.UTF8.GetString(body)));
            var (code, json) = responses[Requests.Count - 1];
            var bytes = Encoding.UTF8.GetBytes(json);
            var head = $"HTTP/1.1 {code} Reply\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
            await stream.WriteAsync(bytes, token);
        }
    }
}
#pragma warning restore SUPEREXP001
