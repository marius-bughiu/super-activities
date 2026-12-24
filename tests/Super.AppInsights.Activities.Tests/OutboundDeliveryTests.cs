using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class OutboundDeliveryTests
{
    private const string Collector = "http://collector.invalid/custom/";
    private const string Direct = """{"proxyMode":"none"}""";
    private const string NoEvents = """[{"displayName":"*","level":"Off"}]""";
    private const string LateSetting = "Super.Tests.LateSetting";

    private static AppInsightsSettings CollectorSettings() => new()
    {
        InstrumentationKey = $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint={Collector}",
    };

    private static RunConfiguration Binding(string json) =>
        new(inputs: new() { [SuperExtensionsSettingKeys.OutboundHttp] = json });

    private static RunConfiguration Proxied(TcpListener proxy) =>
        Binding($$"""{"proxyMode":"explicit","proxyUrl":"http://{{proxy.LocalEndpoint}}"}""");

    [Fact]
    public async Task ProfileTimeoutCoversStalledIngestionResponseBodyAndNextBatchCanRecover()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connection = $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint=http://{listener.LocalEndpoint}";
        var run = Binding("""{"proxyMode":"none","requestTimeoutMs":1000}""");
        using var sink = AzureMonitorEventSink.Create(new AppInsightsSettings(), connection, OutboundHttp.Resolve(run), run);
        using var deadline = new CancellationTokenSource(WorkflowTestHost.Timeout);

        sink.TrackEvent("Stalled", new Dictionary<string, string>());
        var flushing = Task.Run(sink.Flush);
        using (var client = await listener.AcceptTcpClientAsync(deadline.Token))
        {
            using var stream = client.GetStream();
            await DeliveryTests.ReadPostAsync(stream, deadline.Token);
            // Hold the socket open after a successful status and only the first byte of the body.
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{"u8.ToArray(),
                deadline.Token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => flushing.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        sink.TrackEvent("Recovered", new Dictionary<string, string>());
        var recovered = Task.Run(sink.Flush);
        using var next = await listener.AcceptTcpClientAsync(deadline.Token);
        using var response = next.GetStream();
        await DeliveryTests.ReadPostAsync(response, deadline.Token);
        await response.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),
            deadline.Token);
        await recovered.WaitAsync(deadline.Token);
    }

    [Fact]
    public async Task CachedSenderRegistersEachRunAndUsesItsProxyForIngestionAndChecks()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var sender = new StandaloneSender();
        var settings = CollectorSettings();
        var firstRun = Proxied(proxy);
        var secondRun = Proxied(proxy);
        using var timeout = new CancellationTokenSource(WorkflowTestHost.Timeout);
        try
        {
            using var first = sender.Acquire(settings, (message, _) => Assert.Fail(message), firstRun)!;
            using var cached = sender.Acquire(settings, (message, _) => Assert.Fail(message), secondRun)!;
            Assert.Same(first.Delivery, cached.Delivery);
            Assert.False(proxy.Pending());

            var sending = Task.Run(() =>
            {
                using var scope = new RuntimeScope(null, firstRun);
                return first.Delivery.TrackAndFlush("ThroughProxy", new Dictionary<string, string>());
            });
            using (var client = await proxy.AcceptTcpClientAsync(timeout.Token))
            {
                using var stream = client.GetStream();
                await DeliveryTests.ReadPostAsync(stream, timeout.Token);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
            }
            Assert.Null(await sending.WaitAsync(timeout.Token));

            await CheckProbe(firstRun, proxy, timeout.Token);
            Assert.Null(Assert.Single(secondRun.Health.Sinks.Snapshot()).Connectivity);
            await CheckProbe(secondRun, proxy, timeout.Token);
            Assert.Equal(1, Assert.Single(firstRun.Health.Sinks.Snapshot()).Exported);
            Assert.Equal(0, Assert.Single(secondRun.Health.Sinks.Snapshot()).Accepted);
        }
        finally { sender.Retire(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckUsesTheHostProxyBeforeInitializationAndAfterRebinding(bool rebind)
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        using var extension = new AppInsightsActivityExtension(CollectorSettings(), null, Proxied(proxy));
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = NoEvents,
            [SuperExtensionsSettingKeys.OutboundHttp] = Direct,
            [LateSetting] = "asset:Missing"
        });
        var snapshots = new List<SuperStatus>();
        var root = new Sequence();
        if (rebind)
        {
            root.Activities.Add(new SuperInitialize());
            root.Activities.Add(new AddToCollection<SuperStatus>
            {
                Collection = new InArgument<ICollection<SuperStatus>>(_ => snapshots),
                Item = new InArgument<SuperStatus>(context => FailLateLookup(context))
            });
            var corrected = new Dictionary<string, string> { [LateSetting] = "available" };
            root.Activities.Add(new SuperInitialize
            {
                Configuration = new InArgument<Dictionary<string, string>>(_ => corrected)
            });
        }
        var result = new Variable<SuperStatus>("result");
        root.Variables.Add(result);
        root.Activities.Add(new CheckSuperConnections { Status = new OutArgument<SuperStatus>(result) });
        root.Activities.Add(new AddToCollection<SuperStatus>
        {
            Collection = new InArgument<ICollection<SuperStatus>>(_ => snapshots),
            Item = new InArgument<SuperStatus>(result)
        });

        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [extension], projectSettings: settings);
        using var timeout = new CancellationTokenSource(WorkflowTestHost.Timeout);
        // The job itself is reported after the check, even if rules hide every activity.
        var reply = ReplyToProbe(proxy, timeout.Token);
        var rest = reply.ContinueWith(_ => LoopbackIngestion.ReceiveBatchesAsync(proxy, timeout.Token), timeout.Token,
            TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        try
        {
            await Task.Run(() => invoker.Invoke(WorkflowTestHost.Timeout)).WaitAsync(timeout.Token);
            Assert.Equal(rebind ? 2 : 1, snapshots.Count);
            var sink = Assert.Single(snapshots[^1].Sinks);
            Assert.Equal(0, sink.Accepted);
            AssertProbe(sink);
            await reply;
        }
        finally { await timeout.CancelAsync(); }
        Assert.Single(await rest, line => LoopbackIngestion.Is(line, "RequestData"));
        if (rebind)
        {
            Assert.Equal(SuperAttachState.Attached, snapshots[0].Attach?.State);
            Assert.True(snapshots[0].ConfigurationFailed);
            Assert.Equal(SuperAttachState.Attached, snapshots[1].Attach?.State);
        }
        else Assert.Null(snapshots[0].Attach);
        Assert.False(snapshots[^1].ConfigurationFailed);
        Assert.False(proxy.Pending());
    }

    private static SuperStatus FailLateLookup(ActivityContext context)
    {
        var reader = SuperExtensions.SettingsForRun(context);
        Assert.Throws<ConfigurationFailure>(() => reader.TryGetValue(LateSetting, out string _));
        return SuperExtensions.StatusForRun(context);
    }

    [Fact]
    public void RejectedDuplicateSenderDoesNotLeaveAProbeBehind()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = NoEvents,
            [SuperExtensionsSettingKeys.OutboundHttp] =
                $$"""{"proxyMode":"explicit","proxyUrl":"http://{{proxy.LocalEndpoint}}","requestTimeoutMs":500}""",
            [AppInsightsSettingKeys.InstrumentationKey] = CollectorSettings().InstrumentationKey!
        });
        var root = new Sequence { Activities = { new SuperInitialize(), new CheckSuperConnections() } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new NameCollision()], projectSettings: settings);
        var runtime = TestRobot.Create(WorkflowTestHost.Folder, settings);
        invoker.Extensions.Add(runtime);
        invoker.Invoke(WorkflowTestHost.Timeout);
        Assert.Contains(((TestRobot)runtime).Log, line => line.Message.Contains("name 'AppInsights' is already used"));
        Assert.False(proxy.Pending());
    }

    private sealed class NameCollision : IActivityExtension
    {
        public string Name => "AppInsights";
        public bool AppliesTo(Activity activity) => false;
    }

    private static async Task CheckProbe(RunConfiguration run, TcpListener proxy, CancellationToken token)
    {
        var check = OutboundHttp.CheckRegisteredAsync(run, token);
        await ReplyToProbe(proxy, token);
        await check.WaitAsync(token);
        AssertProbe(Assert.Single(run.Health.Sinks.Snapshot()));
    }

    private static async Task ReplyToProbe(TcpListener proxy, CancellationToken token)
    {
        using var client = await proxy.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal($"HEAD {Collector}/v2.1/track HTTP/1.1", await reader.ReadLineAsync(token));
        while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
            Assert.DoesNotMatch("(?i)^Authorization:", header);
        await stream.WriteAsync("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
    }

    private static void AssertProbe(SuperSinkStatus status)
    {
        Assert.Equal("AppInsights", status.Name);
        var result = Assert.IsType<ConnectivityResult>(status.Connectivity);
        Assert.True(result.Reachable);
        Assert.Equal(ConnectivityStage.Http, result.Stage);
        Assert.Equal(405, result.StatusCode);
    }

    [Fact]
    public void StandaloneRejectsInvalidProfilesAndDoesNotReuseAnotherTransport()
    {
        var sender = new StandaloneSender();
        var settings = CollectorSettings();
        var errors = new List<string>();
        var invalid = Binding("""{"proxyMode":"explicit","proxyUrl":"http://private-value@localhost"}""");
        try
        {
            using var first = sender.Acquire(settings, (message, _) => Assert.Fail(message), Binding(Direct))!;
            Assert.Null(sender.Acquire(settings, (message, _) => errors.Add(message), invalid));
            Assert.DoesNotContain("private-value", Assert.Single(errors));
            Assert.Empty(invalid.Health.Sinks.Snapshot());

            var changed = Binding("""{"proxyMode":"none","requestTimeoutMs":3000}""");
            using var other = sender.Acquire(settings, (message, _) => Assert.Fail(message), changed)!;
            Assert.NotSame(first.Delivery, other.Delivery);
            Assert.False(first.Delivery.Completion.IsCompleted);
        }
        finally { sender.Retire(); }
    }

    [Fact]
    public void DormantSendersAndCallerSuppliedSinksRegisterNoProbe()
    {
        var run = Binding(Direct);
        using var scope = new RuntimeScope(null, run);
        using var disabled = new AppInsightsActivityExtension(new AppInsightsSettings { Enabled = false }, null, run);
        using var invalid = new AppInsightsActivityExtension(new AppInsightsSettings { InstrumentationKey = "invalid" }, null, run);
        Assert.Null(((ISinkExtension)disabled).SinkName);
        Assert.Null(((ISinkExtension)invalid).SinkName);
        Assert.Empty(run.Health.Sinks.Snapshot());
        using var sink = new RecordingSink();
        using var custom = new AppInsightsActivityExtension(CollectorSettings(), sink, run);
        Assert.Equal("AppInsights", ((ISinkExtension)custom).SinkName);
        Assert.Null(Assert.Single(run.Health.Sinks.Snapshot()).Connectivity);
    }
}
