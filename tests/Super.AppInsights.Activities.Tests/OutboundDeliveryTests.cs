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

    private static AppInsightsSettings Settings() => new()
    {
        InstrumentationKey = $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint={Collector}",
    };

    private static RunConfiguration Binding(string json) =>
        new(inputs: new() { [SuperExtensionsSettingKeys.OutboundHttp] = json });

    private static RunConfiguration Proxied(TcpListener proxy) =>
        Binding($$"""{"proxyMode":"explicit","proxyUrl":"http://{{proxy.LocalEndpoint}}"}""");

    [Fact]
    public async Task CachedSenderRegistersEachRunAndUsesItsProxyForIngestionAndChecks()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var sender = new StandaloneSender();
        var settings = Settings();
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

    [Fact]
    public async Task PrecreatedHostSenderRegistersItsActualTransportWithTheWorkflow()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var binding = Binding(Direct);
        using var extension = new AppInsightsActivityExtension(Settings(), null, Proxied(proxy));
        using (new RuntimeScope(null, binding))
            Assert.Equal("AppInsights", ((ISinkExtension)extension).SinkName);
        using var timeout = new CancellationTokenSource(WorkflowTestHost.Timeout);
        await CheckProbe(binding, proxy, timeout.Token);
    }

    private static async Task CheckProbe(RunConfiguration run, TcpListener proxy, CancellationToken token)
    {
        var check = OutboundHttp.CheckRegisteredAsync(run, token);
        using var client = await proxy.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal($"HEAD {Collector}/v2.1/track HTTP/1.1", await reader.ReadLineAsync(token));
        while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
            Assert.DoesNotMatch("(?i)^Authorization:", header);
        await stream.WriteAsync("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
        await check.WaitAsync(token);
        var status = Assert.Single(run.Health.Sinks.Snapshot());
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
        var settings = Settings();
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
        using var custom = new AppInsightsActivityExtension(Settings(), sink, run);
        Assert.Equal("AppInsights", ((ISinkExtension)custom).SinkName);
        Assert.Null(Assert.Single(run.Health.Sinks.Snapshot()).Connectivity);
    }
}
