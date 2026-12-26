using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>The sink alone against a receiver on this computer.</summary>
public sealed class SyslogSinkTests : IDisposable
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly SyslogSink.Limits Patient = new(Limit, Limit, TimeSpan.Zero, Limit, Limit, TimeSpan.FromMilliseconds(10));
    // Addresses for examples, which no system has. Nobody answers there, as behind a firewall that drops the packets.
    private static readonly IPAddress[] Silent = [.. Enumerable.Range(1, 3).Select(i => IPAddress.Parse($"192.0.2.{i}"))];
    private readonly ConcurrentQueue<string> _reports = new();
    private readonly DestinationLog _log;
    private readonly List<string> _sent = [];
    private readonly List<IDisposable> _open = [];
    // Each address that a sink connected to or tried to, and how long the others need for an answer.
    private readonly ConcurrentQueue<IPAddress> _tried = new();
    private TimeSpan _delay;
    private int _secured, _overlaps;

    public SyslogSinkTests() => _log = new("The syslog receiver", (message, _) => _reports.Enqueue(message));

    private ConcurrentQueue<string> Reports
    {
        get
        {
            Assert.True(_log.Written.Wait(Limit));
            return _reports;
        }
    }

    public void Dispose()
    {
        foreach (var item in _open) item.Dispose();
        Assert.Equal(0, _overlaps);
        Assert.All(Reports, line => Assert.DoesNotContain("127.0.0.1", line));
    }

    private T Own<T>(T item) where T : IDisposable
    {
        _open.Add(item);
        return item;
    }

    private SyslogSink Sink(SyslogServer server, SyslogSink.Limits? limits = null, string? address = null, bool trusted = true, bool client = false, bool octets = true, int maxBytes = 8192,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        var run = new RunConfiguration(environment: _ => null, machine: () => new Dictionary<string, string>());
        var settings = SyslogSettings.Read(run, address ?? server.Address, out bool encrypted);
        settings = settings with { CountOctets = octets, Encoder = settings.Encoder with { MaxBytes = maxBytes } };
        if (encrypted)
        {
            var profile = HttpProfileSettings.Read(new RunConfiguration(environment: name => name == RunConfiguration.Variable(SuperExtensionsSettingKeys.OutboundHttp) && trusted
                ? JsonSerializer.Serialize(new { caBundle = server.Bundle }) : null, machine: () => new Dictionary<string, string>()), environmentPassword: true);
            settings = settings with { Tls = OutboundHttp.FromSettings(profile, client ? Own(server.IssueClient()) : null).CreateTlsOptions(settings.Host) };
        }
        return new(settings, _log, limits ?? Patient) { Resolve = resolve ?? Dns.GetHostAddressesAsync, Connect = ConnectAsync, Secure = Watch };
    }

    private SslStream Watch(Stream stream)
    {
        Interlocked.Increment(ref _secured);
        return new WatchedStream(stream, () => Interlocked.Increment(ref _overlaps));
    }

    // With OpenSSL, a read during the end of a TLS connection crashes the process, but only in one of many attempts.
    private sealed class WatchedStream(Stream stream, Action overlap) : SslStream(stream)
    {
        private int _reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            try { return await base.ReadAsync(buffer, cancellationToken); }
            finally { Interlocked.Decrement(ref _reads); }
        }

        public override Task ShutdownAsync()
        {
            if (Volatile.Read(ref _reads) > 0) overlap();
            return base.ShutdownAsync();
        }
    }

    private async ValueTask ConnectAsync(TcpClient client, IPAddress address, int port, CancellationToken limit)
    {
        _tried.Enqueue(address);
        await Task.Delay(Silent.Contains(address) ? Timeout.InfiniteTimeSpan : _delay, limit);
        await client.ConnectAsync(address, port, limit);
    }

    private SinkEvent Item(int size = 0)
    {
        string id = Guid.NewGuid().ToString();
        _sent.Add(id);
        var record = new JsonObject
        {
            [Security + "time"] = "2026-03-19T10:15:30.1250000Z", [Security + "id"] = id, [SecurityRecord.Name] = "business", [SecurityRecord.Outcome] = "Reported",
            [TelemetryConventions.ServiceName] = "Invoices ü"
        };
        for (int i = 0; size > 0; i++, size -= 1000) record[TelemetryConventions.PropertyPrefix + "P" + i] = new string('x', 1000);
        return new(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, DateTime.UtcNow);
    }

    private SinkEvent[] Items(int count, int size = 0) => [.. Enumerable.Range(0, count).Select(_ => Item(size))];

    private static string Identity(string message) =>
        JsonDocument.Parse(message[message.IndexOf('{')..]).RootElement.GetProperty(Security + "id").GetString()!;

    private static async Task<int> Missing(SyslogSink sink, params SinkEvent[] batch) =>
        (await (await sink.SendAsync(batch, default).AsTask().WaitAsync(2 * Limit)).WaitAsync(Limit)).Count;

    /// <summary>Let the sink try until it reports a problem, and check that it then gives up all events.</summary>
    private async Task<string> Refused(SyslogSink sink, params SinkEvent[] batch)
    {
        using var end = new CancellationTokenSource();
        var sending = sink.SendAsync(batch, end.Token).AsTask();
        Assert.True(SpinWait.SpinUntil(() => !Reports.IsEmpty, 2 * Limit));
        end.Cancel();
        Assert.Equal(batch.Length, (await (await sending.WaitAsync(Limit)).WaitAsync(Limit)).Count);
        return Assert.Single(Reports);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task EachBatchArrivesInItsOrderOverAConnectionOfItsOwn(bool tls, bool octets)
    {
        var server = Own(new SyslogServer(tls));
        var sink = Sink(server, octets: octets);
        Assert.Equal(0, await Missing(sink, Items(3)));
        Assert.Equal(0, await Missing(sink, Items(100, 5000)));
        Assert.Equal(_sent, server.Messages(octets).Select(Identity));
        Assert.Equal(2, server.Connections);
        Assert.Empty(Reports);
    }

    // The system of the test chooses the version. On Linux and new Windows versions that is TLS 1.3.
    [Fact]
    public async Task ANewerTlsVersionWorksToo()
    {
        var server = Own(new SyslogServer { Protocols = SslProtocols.None });
        Assert.Equal(0, await Missing(Sink(server), Items(50, 5000)));
        Assert.Equal(_sent, server.Messages().Select(Identity));
    }

    [Theory]
    [InlineData("Reset", true)]
    [InlineData("Reset", false)]
    [InlineData("StopInTheMiddle", true)]
    [InlineData("StopInTheMiddle", false)]
    [InlineData("CloseTooEarly", false)]
    public async Task ABrokenConnectionRepeatsTheBatch(string fault, bool tls)
    {
        var server = Own(new SyslogServer(tls));
        server.Faults.Enqueue(Enum.Parse<SyslogFault>(fault));
        // More than the buffers of both systems usually hold, so that a receiver has to read before the batch is sent.
        // CloseTooEarly must not depend on that, so there the sink has time to see the end first.
        var limits = fault == "CloseTooEarly" ? Patient with { Settle = TimeSpan.FromSeconds(3) } : Patient;
        Assert.Equal(0, await Missing(Sink(server, limits, maxBytes: SyslogSettings.MaxBytes), Items(250, 60_000)));
        Assert.Equal(2, server.Connections);
        var ids = server.Messages().Select(Identity).ToArray();
        Assert.Equal(_sent, ids.TakeLast(_sent.Count));
        // One failure is ordinary while a receiver restarts.
        Assert.Empty(Reports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReceiverThatClosesAtOnceHasReadNothing(bool tls)
    {
        var server = Own(new SyslogServer(tls));
        server.Faults.Enqueue(SyslogFault.CloseAtOnce);
        var sending = Missing(Sink(server, Patient with { Settle = TimeSpan.FromSeconds(3) }), Item());
        Assert.Equal(0, await sending);
        Assert.Equal(2, server.Connections);
        Assert.Equal(_sent, server.Messages().Select(Identity));
    }

    [Fact]
    public async Task AReceiverThatNeverEndsTheConnectionConfirmsNothingAndGetsNoCopies()
    {
        var server = Own(new SyslogServer());
        for (int i = 0; i < 3; i++) server.Faults.Enqueue(SyslogFault.NeverClose);
        var sink = Sink(server, Patient with { Close = Short });
        Assert.Equal(2, await Missing(sink, Items(2)));
        Assert.Equal(1, await Missing(sink, Items(1)));
        Assert.Equal(2, server.Connections);
        Assert.Contains("did not end the connection", Assert.Single(Reports));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("host")]
    [InlineData("authority")]
    public async Task ACertificateThatIsNotValidGetsNoEvents(string problem)
    {
        var server = Own(new SyslogServer(expired: problem == "expired", wrongHost: problem == "host"));
        Assert.Contains("the secure connection failed", await Refused(Sink(server, trusted: problem != "authority"), Item()));
        Assert.Empty(server.Received);
    }

    [Fact]
    public async Task AReceiverWithoutTlsGetsNothingFromATlsAddressUntilTheTimeEnds()
    {
        var server = Own(new SyslogServer(tls: false));
        Assert.Equal(1, await Missing(Sink(server, Patient with { Batch = 3 * Short, Connect = Short }, server.Address.Replace("tcp", "tls")), Item()));
        Assert.DoesNotContain(server.Received, bytes => System.Text.Encoding.UTF8.GetString(bytes).Contains(_sent[0]));
        Assert.NotEmpty(Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReceiverCanAskForTheClientCertificateOfTheNetworkSettings(bool newest)
    {
        var server = Own(new SyslogServer(requireClient: true) { Protocols = newest ? SslProtocols.None : SslProtocols.Tls12 });
        Assert.Equal(0, await Missing(Sink(server, client: true), Item()));
        Assert.Equal(_sent, server.Messages().Select(Identity));
        // The receiver can refuse a sender without a certificate after the handshake of the sender has ended.
        await Refused(Sink(server, Patient with { Settle = 2 * Limit }), Item());
        Assert.Single(server.Received);
    }

    [Fact]
    public async Task NoReadIsOpenWhileTheSinkEndsATlsConnection()
    {
        var server = Own(new SyslogServer());
        Assert.Equal(0, await Missing(Sink(server), Items(3)));
        Assert.Equal(1, _secured);
        Assert.Equal(0, _overlaps);
    }

    [Fact]
    public async Task AMissingReceiverIsTriedAgain()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string address = $"tcp://{listener.LocalEndpoint}";
        listener.Stop();
        var server = Own(new SyslogServer());
        Assert.Contains("could not be reached. Super repeats", await Refused(Sink(server, address: address), Item()));
    }

    [Fact]
    public async Task TheWaitForARefusalIsNoPartOfTheTimeToConnect()
    {
        var server = Own(new SyslogServer());
        Assert.Equal(0, await Missing(Sink(server, Patient with { Connect = Limit / 5, Settle = Limit / 4 }), Item()));
        Assert.Equal(_sent, server.Messages().Select(Identity));
    }

    [Fact]
    public async Task ASlowLookupIsNotWaitedForTwice()
    {
        var server = Own(new SyslogServer(tls: false));
        TimeSpan lookup = Limit / 2;
        long start = Environment.TickCount64;
        Assert.Equal(0, await Missing(Sink(server, resolve: async (_, limit) =>
        {
            await Task.Delay(lookup, limit);
            return [IPAddress.Loopback];
        }), Item()));
        Assert.InRange(Environment.TickCount64 - start, 0, 2 * lookup.TotalMilliseconds - 100);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task ABatchStartsWithTheAddressThatTookTheLastOne()
    {
        if (!Socket.OSSupportsIPv6) return;
        var server = Own(new SyslogServer(tls: false));
        var sink = Sink(server, address: $"tcp://localhost:{server.Port}", resolve: (_, _) => Task.FromResult(new[] { IPAddress.IPv6Loopback, IPAddress.Loopback }));
        Assert.Equal(0, await Missing(sink, Item()));
        // Now the first address answers too.
        var other = new TcpListener(IPAddress.IPv6Loopback, server.Port);
        other.Start();
        try
        {
            Assert.Equal(0, await Missing(sink, Item()));
            Assert.False(other.Pending());
            // After a failure the next address has its turn.
            server.Faults.Enqueue(SyslogFault.Reset);
            var sending = Missing(sink, Item());
            using var second = await other.AcceptTcpClientAsync().WaitAsync(Limit);
            Assert.Equal(3, server.Connections);
            var bytes = new byte[8192];
            while (await second.GetStream().ReadAsync(bytes) > 0) { }
            second.Close();
            Assert.Equal(0, await sending);
        }
        finally { other.Stop(); }
        Assert.Equal(_sent.Take(2), server.Messages().Select(Identity));
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task AddressesThatNobodyAnswersLeaveTimeForTheLastOne()
    {
        var server = Own(new SyslogServer());
        IPAddress[] addresses = [.. Silent, IPAddress.Loopback];
        var sink = Sink(server, resolve: (_, _) => Task.FromResult(addresses));
        long start = Environment.TickCount64;
        Assert.Equal(0, await Missing(sink, Item()));
        // Equal parts would take 11.25 seconds here, and in a real run longer than its end waits by default.
        Assert.InRange(Environment.TickCount64 - start, 0, 11_000);
        // The next batch loses no time.
        Assert.Equal(0, await Missing(sink, Item()));
        Assert.Equal([.. addresses, IPAddress.Loopback], _tried);
        Assert.Equal(_sent, server.Messages().Select(Identity));
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task OneAddressHasTheWholeTimeToAnswer()
    {
        var server = Own(new SyslogServer(tls: false));
        _delay = Limit / 7;
        Assert.Equal(0, await Missing(Sink(server, Patient with { Connect = Limit / 5 }), Item()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheEndOfTheRunOrOfTheBatchEndsAConnect(bool run)
    {
        var server = Own(new SyslogServer());
        using var cancel = new CancellationTokenSource();
        var sink = Sink(server, Patient with { Batch = run ? 8 * Limit : Short, Connect = 8 * Limit }, resolve: (_, _) => Task.FromResult(new[] { Silent[0], IPAddress.Loopback }));
        var sending = sink.SendAsync(Items(2), cancel.Token).AsTask();
        if (run)
        {
            Assert.True(SpinWait.SpinUntil(() => !_tried.IsEmpty, Limit));
            cancel.Cancel();
        }
        Assert.Equal(2, (await await sending.WaitAsync(Limit)).Count);
        Assert.DoesNotContain(IPAddress.Loopback, _tried);
        Assert.Contains("did not answer in time", Assert.Single(Reports));
    }

    [Fact]
    public async Task AfterAnAddressThatHangsTheNextOneHasItsTurn()
    {
        if (!Socket.OSSupportsIPv6) return;
        var server = Own(new SyslogServer());
        // This one accepts the connection and never answers the handshake.
        var other = new TcpListener(IPAddress.IPv6Loopback, server.Port);
        other.Start();
        IPAddress[] addresses = [Silent[0], IPAddress.IPv6Loopback, IPAddress.Loopback];
        try { Assert.Equal(0, await Missing(Sink(server, Patient with { Connect = Limit / 5 }, resolve: (_, _) => Task.FromResult(addresses)), Item())); }
        finally { other.Stop(); }
        // The second attempt begins with the third address.
        Assert.Equal(addresses, _tried.Take(3));
        Assert.Equal(_sent, server.Messages().Select(Identity));
    }

    [Fact]
    public async Task ANameWithoutAnAddressIsTriedAgain()
    {
        var server = Own(new SyslogServer());
        Assert.Contains("could not be reached. Super repeats", await Refused(Sink(server, resolve: (_, _) => Task.FromResult(Array.Empty<IPAddress>())), Item()));
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task ACancellationEndsAWaitForTheReceiver()
    {
        var server = Own(new SyslogServer());
        server.Faults.Enqueue(SyslogFault.NeverClose);
        using var cancel = new CancellationTokenSource();
        var sending = Sink(server).SendAsync(Items(2), cancel.Token).AsTask();
        Assert.True(SpinWait.SpinUntil(() => server.Received.Length == 1, Limit));
        cancel.Cancel();
        Assert.Equal(2, (await await sending.WaitAsync(Limit)).Count);
        // Nothing was or will be repeated, so the log must not say that.
        Assert.Contains("did not end the connection", Assert.Single(Reports));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sink(server).SendAsync(Items(1), cancel.Token).AsTask());
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task AWaitingEndOfTheRunBringsTheNextAttemptForward()
    {
        var server = Own(new SyslogServer());
        server.Faults.Enqueue(SyslogFault.Reset);
        // Without the hurry the second attempt would start after 15 seconds at the earliest.
        var sink = Sink(server, Patient with { Batch = 4 * Limit, FirstWait = 2 * Limit });
        var sending = Missing(sink, Item());
        Assert.True(SpinWait.SpinUntil(() => server.Connections == 1, Limit));
        long start = Environment.TickCount64;
        sink.Hurry(start + (long)Limit.TotalMilliseconds);
        Assert.Equal(0, await sending);
        Assert.InRange(Environment.TickCount64 - start, 0, 12_000);
    }

    [Fact]
    public async Task AnEventThatDoesNotFitLeavesTheOthersAlone()
    {
        var server = Own(new SyslogServer());
        // Numbers are never left out. No limit that an operator can set is that low.
        var record = JsonNode.Parse(Item().Properties["Record"])!.AsObject();
        for (int i = 0; i < 100; i++) record["number" + i] = i;
        var large = new SinkEvent(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, DateTime.UtcNow);
        _sent.Clear();
        var missing = await (await Sink(server, maxBytes: 1000).SendAsync([Item(), large, Item(5000)], default)).WaitAsync(Limit);
        Assert.Equal([1], missing);
        Assert.Equal(_sent, server.Messages().Select(Identity));
        Assert.Contains("MaxBytes", Assert.Single(Reports));
    }
}
