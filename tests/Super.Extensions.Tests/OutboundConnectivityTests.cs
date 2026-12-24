using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class OutboundConnectivityTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Fact]
    public void StudioUsesTheSharedParserAndAcceptsOnlyAssetReferencesForCredentials()
    {
        var service = new StubSettingsService();
        SuperExtensionsDesignRegistration.Register(service);
        SingleValueEditorDescription<string> Editor(string key) =>
            Assert.Single(service.Settings.OfType<SingleValueEditorDescription<string>>(), item => item.Key == key);
        var http = Editor(SuperExtensionsSettingKeys.OutboundHttp);
        Assert.Equal("Outbound HTTP", http.Label);
        Assert.Empty(http.Validate("""{"proxyMode":"none"}"""));
        Assert.NotEmpty(http.Validate("""{"proxyMode":"explicit"}"""));
        var password = Editor(SuperExtensionsSettingKeys.ProxyPassword);
        Assert.Empty(password.Validate(""));
        Assert.Empty(password.Validate("asset:Proxy"));
        Assert.NotEmpty(password.Validate("example"));
    }

    [Fact]
    public void EqualSettingsShareAProfileAndDisconnectedClientsCannotDisposeTheSharedHandler()
    {
        var first = OutboundHttp.Resolve(null);
        Assert.Null(first.StoragePartition);
        Assert.Same(first, OutboundHttp.Resolve(Run("{}")));
        var run = Run("""{"requestTimeoutMs":2500,"proxyMode":"none","minimumTls":"1.3"}""");
        var specific = OutboundHttp.Resolve(run);
        Assert.Same(specific, OutboundHttp.Resolve(run));
        Assert.False(first.SharesTransportWith(specific));
        Assert.NotNull(specific.StoragePartition);
        specific.CreateClient().Dispose();
        using var client = specific.CreateClient();
        Assert.Equal(TimeSpan.FromMilliseconds(2500), client.Timeout);
        var options = specific.CreateTlsOptions("example.test");
        Assert.Equal(SslProtocols.Tls13, options.EnabledSslProtocols);
        Assert.Equal("example.test", options.TargetHost);
        options.TargetHost = "changed";
        Assert.Equal("example.test", specific.CreateTlsOptions("example.test").TargetHost);
        Assert.Throws<ArgumentException>(() => specific.CreateTlsOptions("https://example.test/"));
    }

    [Fact]
    public void ALateConfigurationFailurePreventsReuseOfACachedTransport()
    {
        var binding = new RunConfiguration(inputs: new() { ["Example.Setting"] = "asset:Missing" });
        Assert.NotNull(OutboundHttp.Resolve(binding));
        Assert.Throws<ConfigurationFailure>(() => binding.Resolve("Example.Setting"));
        Assert.Throws<ConfigurationFailure>(() => OutboundHttp.Resolve(binding));
    }

    [Fact]
    public void PasswordRotationReplacesTheHandlerWithoutPuttingThePasswordInTheStorageKey()
    {
        OutboundHttp Read(string value)
        {
            using var secret = SafeCaptureTests.SecureText(value);
            return OutboundHttp.Resolve(new RunConfiguration(inputs: new()
            {
                [SuperExtensionsSettingKeys.OutboundHttp] =
                    """{"proxyMode":"explicit","proxyUrl":"http://127.0.0.1:8080","proxyUsername":"fixture"}"""
            }, credentials: new() { [SuperExtensionsSettingKeys.ProxyPassword] = secret }));
        }

        var first = Read("first");
        var next = Read("replacement");
        Assert.Same(first, Read("first"));
        Assert.NotSame(first, next);
        Assert.Equal(first.StoragePartition, next.StoragePartition);
        Assert.DoesNotContain("first", first.ToString());
    }

    [Fact]
    public async Task Tls13MinimumRejectsATls12OnlyCollector()
    {
        await using var server = new OutboundTestServer();
        var client = OutboundHttp.Resolve(Run(JsonSerializer.Serialize(new
        {
            caBundle = server.Bundle, proxyMode = "none", minimumTls = "1.3", requestTimeoutMs = 5000
        })));
        var check = await client.CheckAsync(server.Endpoint);
        Assert.False(check.Reachable);
        Assert.Null(server.Method);
        Assert.Equal(ConnectivityStage.Tls, check.Stage);
    }

    [Theory]
    [InlineData("https://example.test", true)]
    [InlineData("https://x.example.test", false)]
    [InlineData("https://X.Y.EXAMPLE.TEST.:8443/a", false)]
    [InlineData("https://notexample.test", true)]
    [InlineData("https://example.test.invalid", true)]
    [InlineData("https://exact.test:9443", false)]
    [InlineData("https://other.exact.test", true)]
    public void BypassPatternsMatchWholeHostsWithoutResolvingThem(string url, bool viaProxy)
    {
        var transport = OutboundHttp.Resolve(Run(
            """{"proxyMode":"explicit","proxyUrl":"http://127.0.0.1:8123","bypass":["*.example.test","exact.test"]}"""));
        Assert.Equal(viaProxy, transport.UsesProxy(new Uri(url)));
    }

    [Fact]
    public async Task ALoopbackDestinationKeepsTrustAndTimeoutsWithoutTheProxy()
    {
        await using var server = new OutboundTestServer();
        await using var proxy = new OutboundTestServer(proxyAuthorization: "Basic fixture");
        var transport = OutboundHttp.Resolve(Run(JsonSerializer.Serialize(new
        {
            proxyMode = "explicit", proxyUrl = proxy.Proxy, caBundle = server.Bundle, requestTimeoutMs = 9000
        })));
        Assert.False((await transport.CheckAsync(server.Endpoint)).Reachable);
        int refused = proxy.Challenges;
        Assert.True(refused > 0);

        var direct = transport.For(server.Endpoint);
        Assert.False(direct.UsesProxy(server.Endpoint));
        Assert.True((await direct.CheckAsync(server.Endpoint)).Reachable);
        Assert.Equal(refused, proxy.Challenges);
        using var client = direct.CreateClient();
        Assert.Equal(TimeSpan.FromSeconds(9), client.Timeout);

        // One transport per route keeps the registered destination and its connections.
        Assert.Same(direct, transport.For(new Uri("http://localhost:4318")));
        Assert.Same(direct, direct.For(server.Endpoint));
        Assert.Same(transport, transport.For(new Uri("https://collector.example.org")));
        Assert.True(transport.UsesProxy(server.Endpoint));
    }

    [Fact]
    public async Task PrivateCaRotationReplacesTrustEvenWhenTheBundlePathDoesNotChange()
    {
        await using var a = new OutboundTestServer();
        await using var b = new OutboundTestServer();
        var json = JsonSerializer.Serialize(new { proxyMode = "none", caBundle = a.Bundle });
        var first = OutboundHttp.Resolve(Run(json));
        File.Copy(b.Bundle, a.Bundle, overwrite: true);
        var next = OutboundHttp.Resolve(Run(json));
        Assert.NotEqual(first.StoragePartition, next.StoragePartition);
        Assert.True((await first.CheckAsync(a.Endpoint)).Reachable);
        Assert.False((await next.CheckAsync(a.Endpoint)).Reachable);
        Assert.True((await next.CheckAsync(b.Endpoint)).Reachable);
        File.WriteAllText(a.Bundle, "not a certificate");
        var error = Assert.Throws<ArgumentException>(() => OutboundHttp.Resolve(Run(json)));
        Assert.DoesNotContain(a.Bundle, error.ToString());
    }

    [Fact]
    public void MissingStoreIdentityStopsCreationWithoutRevealingTheIdentifier()
    {
        var thumbprint = new string('A', 40);
        var error = Assert.Throws<ArgumentException>(() => OutboundHttp.Resolve(Run(
            JsonSerializer.Serialize(new { clientCertificate = thumbprint }))));
        Assert.DoesNotContain(thumbprint, error.ToString());
    }

    [Fact]
    public void UninitializedActivityDoesNotStartTrackingOrContactAServer()
    {
        var activity = new CheckSuperConnections();
        var status = Assert.IsType<SuperStatus>(new WorkflowInvoker(activity).Invoke(Limit)["Status"]);
        Assert.Null(status.Attach);
        Assert.Empty(status.Sinks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkflowStartsChecksOnlyOnRequestAndALaterReadPreservesTheResult(bool adapted)
    {
        await using var server = new OutboundTestServer();
        var observed = new List<SuperStatus>();
        var status = new Variable<SuperStatus>("status");
        var root = new Sequence
        {
            Variables = { status },
            Activities =
            {
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        Configuration(server.Bundle))
                },
                new GetSuperStatus { Status = new OutArgument<SuperStatus>(status) },
                Save(), new CheckSuperConnections { Status = new OutArgument<SuperStatus>(status) },
                Save(), new GetSuperStatus { Status = new OutArgument<SuperStatus>(status) }, Save()
            }
        };
        if (!adapted) root.Activities.Insert(1, new Register(server.Endpoint));
        var invoker = new WorkflowInvoker(root);
#pragma warning disable SUPEREXP001
        if (adapted)
            invoker.UseSuperExtensions(root, [SuperExtensions.Adapt(new Observer(server.Endpoint))]);
#pragma warning restore SUPEREXP001
        invoker.Invoke(Limit);
        Assert.Equal(3, observed.Count);
        Assert.Null(Assert.Single(observed[0].Sinks).Connectivity);
        var result = Assert.Single(observed[1].Sinks);
        Assert.Equal(0, result.Accepted);
        Assert.Equal(0, result.Dropped);
        Assert.Equal(0, result.Failed);
        Assert.Equal(result, Assert.Single(observed[2].Sinks));
        Assert.Equal("HEAD", server.Method);
        Assert.True(result.Connectivity?.Reachable);
        Assert.Equal(204, result.Connectivity?.StatusCode);
        var serializer = new DataContractSerializer(typeof(SuperStatus));
        using var data = new MemoryStream();
        serializer.WriteObject(data, observed[1]);
        Assert.DoesNotContain(server.Endpoint.AbsoluteUri, Encoding.UTF8.GetString(data.ToArray()));
        data.Position = 0;
        var copy = Assert.IsType<SuperStatus>(serializer.ReadObject(data));
        Assert.Equal(result, Assert.Single(copy.Sinks));

        Activity Save() => new AddToCollection<SuperStatus>
        {
            Collection = new InArgument<ICollection<SuperStatus>>(_ => observed),
            Item = new InArgument<SuperStatus>(status)
        };
    }

    private static Dictionary<string, string> Configuration(string path) => new()
    {
        [SuperExtensionsSettingKeys.OutboundHttp] = JsonSerializer.Serialize(new { proxyMode = "none", caBundle = path })
    };

#pragma warning disable SUPEREXP001
    [Theory]
    [InlineData("breaker")]
    [InlineData("dormant")]
    [InlineData("getter throws")]
    [InlineData("stopped registering")]
    [InlineData("callback throws")]
    [InlineData("label changed")]
    public async Task OnlySuccessfulActiveRegistrationsAreCheckedAndStandaloneSurvives(string change)
    {
        using var listener = Listen();
        using var standalone = Listen();
        var run = Run("""{"proxyMode":"none","requestTimeoutMs":1500}""");
        var observer = new ChangingObserver(Endpoint(listener));
        var extension = SuperExtensions.Adapt(observer);
        var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), false,
            new ExtensionFailureTracker(1), supplied: ExtensionRegistry.ForHost([extension]));
        var transport = OutboundHttp.Resolve(run);
        transport.RegisterSink(run, "Standalone", Endpoint(standalone));
        var check = OutboundHttp.CheckRegisteredAsync(run, dispatcher: dispatcher);
        await Task.WhenAll(Respond(listener, 204), Respond(standalone, 405));
        await check.WaitAsync(Limit);
        Assert.Equal(204, Report("Fixture")?.StatusCode);
        Assert.Equal(405, Report("Standalone")?.StatusCode);

        observer.Change = change;
        if (change == "breaker") dispatcher.Failures.RecordFailure(extension, "AppliesTo", null, new Exception());
        check = OutboundHttp.CheckRegisteredAsync(run, dispatcher: dispatcher);
        await Respond(standalone, 200);
        await check.WaitAsync(Limit);
        Assert.False(listener.Pending());
        Assert.Null(Report("Fixture"));
        Assert.Equal(200, Report("Standalone")?.StatusCode);
        Assert.Equal(change is "breaker" or "dormant" or "getter throws" ? 1 : 2, observer.Calls);

        ConnectivityResult? Report(string name) =>
            Assert.Single(run.Health.Sinks.Snapshot(), s => s.Name == name).Connectivity;
    }

    // Each destination has a pipeline and a name of its own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnExtensionCanRegisterSeveralDestinations(bool fails)
    {
        using var first = Listen();
        using var second = Listen();
        var run = Run("""{"proxyMode":"none","requestTimeoutMs":1500}""");
        var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), false,
            new ExtensionFailureTracker(1), supplied: ExtensionRegistry.ForHost([new SeveralDestinations(fails, Endpoint(first), Endpoint(second))]));
        var check = OutboundHttp.CheckRegisteredAsync(run, dispatcher: dispatcher);
        if (!fails) await Task.WhenAll(Respond(first, 204), Respond(second, 405));
        await check.WaitAsync(Limit);
        Assert.Equal(fails ? [] : [("Destination1", 204), ("Destination2", 405)],
            run.Health.Sinks.Snapshot().Select(sink => (sink.Name, sink.Connectivity!.StatusCode!.Value)).Order());
        Assert.False(first.Pending() || second.Pending());
    }

    private sealed class SeveralDestinations(bool fails, params Uri[] endpoints) : IActivityExtension, IConnectivitySource
    {
        public string Name => "Several";
        public bool AppliesTo(Activity activity) => false;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }

        public void RegisterConnectivity(RunConfiguration settings)
        {
            for (int i = 0; i < endpoints.Length; i++) OutboundHttp.Resolve(settings).RegisterSink(settings, $"Destination{i + 1}", endpoints[i]);
            if (fails) throw new InvalidOperationException();
        }
    }

    private sealed class ChangingObserver(Uri endpoint) : IActivityObserver, ISinkExtension
    {
        public string Name => "Changing";
        public string? Change { get; set; }
        public int Calls { get; private set; }
        public string? SinkName => Change switch
        {
            "dormant" => null,
            "getter throws" => throw new InvalidOperationException(),
            "label changed" => "Other",
            _ => "Fixture"
        };
        public ObserverCapabilities Capabilities => ObserverCapabilities.None;
        public void RegisterConnectivity(UiPath.Activities.Api.Base.IActivitiesSettingsReader settings)
        {
            Calls++;
            if (Change == "stopped registering") return;
            OutboundHttp.Resolve(settings).RegisterSink(settings, "Fixture", endpoint);
            if (Change == "callback throws") throw new InvalidOperationException();
        }
    }

    private sealed class Observer(Uri endpoint) : IActivityObserver, ISinkExtension
    {
        public string Name => "Adapted";
        public string SinkName => "Fixture";
        public ObserverCapabilities Capabilities => ObserverCapabilities.None;
        public void RegisterConnectivity(UiPath.Activities.Api.Base.IActivitiesSettingsReader settings) =>
            OutboundHttp.Resolve(settings).RegisterSink(settings, SinkName, endpoint);
    }
#pragma warning restore SUPEREXP001

    private sealed class Register(Uri endpoint) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
            var run = SuperExtensions.SettingsForRun(context);
            OutboundHttp.Resolve(run).RegisterSink(run, "Fixture", endpoint);
        }
    }

    [Theory]
    [InlineData(204)]
    [InlineData(302)]
    [InlineData(405)]
    [InlineData(407)]
    [InlineData(503)]
    public async Task HttpResponseDoesNotFollowRedirectsAndIsSeparateFromDelivery(int status)
    {
        using var listener = Listen();
        var run = Run("""{"proxyMode":"none"}""");
        var transport = OutboundHttp.Resolve(run);
        var check = transport.CheckAsync(Endpoint(listener));
        await Respond(listener, status);
        var result = await check.WaitAsync(Limit);
        Assert.Equal(status, result.StatusCode);
        Assert.Equal(status != 407, result.Reachable);
        Assert.Equal(status == 407 ? ConnectivityStage.Proxy : ConnectivityStage.Http, result.Stage);
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task EarlierStandaloneRequestCannotOverwriteANewerCheckOnTheSameRoute()
    {
        using var listener = Listen();
        var run = Run("""{"proxyMode":"none"}""");
        var transport = OutboundHttp.Resolve(run);
        transport.RegisterSink(run, "Fixture", Endpoint(listener));
        var earlier = OutboundHttp.CheckRegisteredAsync(run);
        using var first = await listener.AcceptTcpClientAsync().WaitAsync(Limit);
        var later = OutboundHttp.CheckRegisteredAsync(run);
        await Respond(listener, 204);
        await later.WaitAsync(Limit);
        var newer = Assert.Single(run.Health.Sinks.Snapshot()).Connectivity;
        Assert.Equal(204, newer?.StatusCode);
        await Reply(first, 503);
        await earlier.WaitAsync(Limit);
        Assert.Same(newer, Assert.Single(run.Health.Sinks.Snapshot()).Connectivity);
    }

    [Fact]
    public async Task AddressOrRunChangesInvalidateOldResultsAndInFlightReports()
    {
        using var listener = Listen();
        var state = new RunConfigurationState();
        var run = state.Current = new RunConfiguration(state: state, inputs: new()
            { [SuperExtensionsSettingKeys.OutboundHttp] = """{"proxyMode":"none"}""" });
        var transport = OutboundHttp.Resolve(run);
        var address = Endpoint(listener);
        transport.RegisterSink(run, "Fixture", address);
        var pending = OutboundHttp.CheckRegisteredAsync(run);
        var request = await listener.AcceptTcpClientAsync().WaitAsync(Limit);
        transport.RegisterSink(run, "Fixture", new Uri(address, "/different"));
        await Reply(request, 200);
        await pending.WaitAsync(Limit);
        Assert.Null(Assert.Single(state.Health.Sinks.Snapshot()).Connectivity);
        pending = OutboundHttp.CheckRegisteredAsync(run);
        await Respond(listener, 204);
        await pending.WaitAsync(Limit);
        Assert.Equal(204, Assert.Single(state.Health.Sinks.Snapshot()).Connectivity?.StatusCode);
        transport.RegisterSink(run, "Fixture", new Uri(address, "/different"));
        Assert.NotNull(Assert.Single(state.Health.Sinks.Snapshot()).Connectivity);
        state.Current = new RunConfiguration(state: state);
        Assert.Null(Assert.Single(state.Health.Sinks.Snapshot()).Connectivity);
    }

    [Fact]
    public async Task OnlyTheIdentityClientBypassesTheExplicitProxyForLocalTokenRequests()
    {
        using var listener = Listen();
        using var proxy = Listen();
        var profile = OutboundHttp.Resolve(Run(JsonSerializer.Serialize(new
        {
            proxyMode = "explicit", proxyUrl = $"http://{proxy.LocalEndpoint}", requestTimeoutMs = 5000
        })));
        using var client = profile.CreateIdentityClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, Endpoint(listener));
        var check = client.SendAsync(request);
        await Respond(listener, 204);
        using var response = await check.WaitAsync(Limit);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(proxy.Pending());

        var delivery = profile.CheckAsync(Endpoint(listener));
        await Respond(proxy, 407);
        Assert.Equal(ConnectivityStage.Proxy, (await delivery.WaitAsync(Limit)).Stage);
    }

    [Fact]
    public async Task CancelingAWorkflowStopsAConnectionCheckWithoutWaitingForHeaders()
    {
        using var listener = Listen();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ =>
                        new Dictionary<string, string> { { SuperExtensionsSettingKeys.OutboundHttp, "{\"proxyMode\":\"none\"}" } })
                },
                new Register(Endpoint(listener)),
                new CheckSuperConnections()
            }
        };
        var app = new WorkflowApplication(root);
        var done = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Aborted = e => done.TrySetException(e.Reason);
        app.Completed = e => done.TrySetResult(e.CompletionState);
        app.Run(Limit);
        using var client = await listener.AcceptTcpClientAsync().WaitAsync(Limit);
        app.Cancel(Limit);
        Assert.Equal(ActivityInstanceState.Canceled, await done.Task.WaitAsync(Limit));
    }

    [Fact]
    public async Task CancellationIsDistinctFromRequestTimeoutAndProxyNameResolution()
    {
        using var listener = Listen();
        var shortTimeout = OutboundHttp.Resolve(Run("""{"proxyMode":"none","requestTimeoutMs":100}"""));
        var timeout = await shortTimeout.CheckAsync(Endpoint(listener)).WaitAsync(Limit);
        Assert.False(timeout.Reachable);
        Assert.Equal(ConnectivityStage.Http, timeout.Stage);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            shortTimeout.CheckAsync(Endpoint(listener), cancellation.Token));
        var error = new HttpRequestException("message intentionally ignored", new SocketException((int)SocketError.HostNotFound));
        Assert.Equal(ConnectivityStage.Dns, OutboundHttp.FailureStage(error, false, true));
        Assert.Equal(ConnectivityStage.Proxy, OutboundHttp.FailureStage(error, true, true));
        await Assert.ThrowsAsync<ArgumentException>(() => shortTimeout.CheckAsync(new Uri("http://user:example@localhost/")));
        Assert.Throws<ArgumentException>(() => shortTimeout.RegisterSink(null, "bad name", Endpoint(listener)));
    }

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    private static Uri Endpoint(TcpListener listener) => new($"http://{listener.LocalEndpoint}/test");
    private static RunConfiguration Run(string json) => new(inputs: new() { [SuperExtensionsSettingKeys.OutboundHttp] = json });
    private static async Task Respond(TcpListener listener, int code) =>
        await Reply(await listener.AcceptTcpClientAsync().WaitAsync(Limit), code);
    private static async Task Reply(TcpClient client, int code)
    {
        using (client)
        {
            var stream = client.GetStream();
            using var input = new StreamReader(stream, leaveOpen: true);
            Assert.StartsWith("HEAD ", await input.ReadLineAsync().WaitAsync(Limit));
            while (await input.ReadLineAsync().WaitAsync(Limit) is { Length: > 0 }) { }
            var headers = $"HTTP/1.1 {code} Response\r\nConnection: close\r\nContent-Length: 0\r\nLocation: /redirect\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
        }
    }
}
