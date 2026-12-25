using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>The sink alone against a model of the HTTP Event Collector.</summary>
public sealed class SplunkSinkTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 3, 19, 10, 15, 30, 125, DateTimeKind.Utc);
    private static readonly SplunkSink.Limits Quick = new(Limit, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40), Limit);
    private readonly HecServer _server = new();
    private readonly ConcurrentQueue<string> _reports = new();
    private readonly List<SecurityHttp> _clients = [];
    private readonly List<string> _sent = [];

    /// <summary>The Robot log. No result waits for it, so this does.</summary>
    private ConcurrentQueue<string> Reports
    {
        get
        {
            Assert.True(Task.WaitAll([.. _clients.Select(client => client.Written)], Limit));
            return _reports;
        }
    }

    public void Dispose()
    {
        _server.Dispose();
        Assert.All(_reports, line => Assert.DoesNotContain(HecServer.Token, line));
        Assert.All(_reports, line => Assert.DoesNotContain(HecServer.AckToken, line));
        Assert.All(_reports, line => Assert.DoesNotContain("127.0.0.1", line));
    }

    /// <summary>A sink for a collector whose answers the test decides about.</summary>
    private SplunkSink Scripted(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> answer, SplunkSink.Limits limits, bool acknowledge = true,
        double firstWaitMs = 10, TimeSpan? timeout = null, Action? logging = null) =>
        new(new(new Uri("http://localhost/services/collector/event"), HecServer.AckToken, new(null, "s", "s", null), false, acknowledge),
            Client(new HttpClient(new Script(answer)) { Timeout = timeout ?? 4 * Limit }, firstWaitMs, logging), limits);

    private SecurityHttp Client(HttpClient client, double firstWaitMs, Action? logging = null)
    {
        var http = new SecurityHttp(client, "Splunk", (message, _) =>
        {
            logging?.Invoke();
            _reports.Enqueue(message);
        }, firstWaitMs);
        _clients.Add(http);
        return http;
    }

    private sealed class Script(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            await answer(request, await request.Content!.ReadAsStringAsync(token), token);
    }

    /// <summary>The start of an answer. Then the connection breaks or nothing more comes.</summary>
    private sealed class Partial(bool stalls) : MemoryStream("""{"text":"Succ"""u8.ToArray())
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position < Length) return Read(buffer.Span);
            if (stalls) await Task.Delay(Timeout.Infinite, token);
            throw new IOException("synthetic");
        }
    }

    private static bool IsQuestion(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.EndsWith("/ack");
    private static string Channel(HttpRequestMessage request) => request.Headers.GetValues("X-Splunk-Request-Channel").Single();
    private static HttpResponseMessage Reply(string json, int status = 200) => new((System.Net.HttpStatusCode)status) { Content = new StringContent(json) };
    private static HttpResponseMessage Accepted(long id) => Reply($$"""{"text":"Success","code":0,"ackId":{{id}}}""");
    private static HttpResponseMessage Busy()
    {
        var busy = Reply("""{"text":"Server is busy","code":9}""", 503);
        busy.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
        return busy;
    }
    /// <summary>Confirm these requests out of the ones in the question.</summary>
    private static HttpResponseMessage Confirmed(string question, Func<long, bool> done) => Reply(JsonSerializer.Serialize(
        new { acks = JsonNode.Parse(question)!["acks"]!.AsArray().Select(id => (long)id!).ToDictionary(id => id.ToString(), done) }));
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private SplunkSink Sink(bool acknowledge = false, bool compress = false, string? token = null, string? index = null, SplunkSink.Limits? limits = null,
        bool patient = false) =>
        new(new(new Uri(_server.Address + "/services/collector/event"), token ?? (acknowledge ? HecServer.AckToken : HecServer.Token),
            new(index, "super:security", "robots", null), compress, acknowledge),
            Client(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectCallback = patient ? Patient : null }), firstWaitMs: 10),
            limits ?? Quick);

    /// <summary>Like Windows, try a refused connection again for two seconds. The server can be back before that.</summary>
    private static async ValueTask<Stream> Patient(SocketsHttpConnectionContext context, CancellationToken token)
    {
        for (long end = Environment.TickCount64 + 2000; ; await Task.Delay(100, token))
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(context.DnsEndPoint, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                if (ex.SocketErrorCode != SocketError.ConnectionRefused || Environment.TickCount64 >= end) throw;
            }
        }
    }

    private SinkEvent Item(int size = 0, string? index = null)
    {
        string id = Guid.NewGuid().ToString();
        _sent.Add(id);
        var record = new JsonObject
        {
            [SecurityRecord.Prefix + "time"] = Time.ToString("O"), [SecurityRecord.Prefix + "id"] = id, [SecurityRecord.Name] = "file.write",
            [SecurityRecord.Outcome] = "Closed", [TelemetryConventions.HostName] = "ROBOT-7", [SecurityRecord.UserName] = "robot",
            [TelemetryConventions.ServiceName] = "Invoices ü", ["padding"] = new string('x', size)
        };
        return new SplunkTarget(index, null).Apply(new(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, Time));
    }

    private SinkEvent[] Items(int count, int size = 0) => [.. Enumerable.Range(0, count).Select(_ => Item(size))];

    /// <summary>Whether the sink reports the batch as delivered.</summary>
    private static async Task<bool> Export(SplunkSink sink, params SinkEvent[] batch) =>
        await Record.ExceptionAsync(() => sink.ExportAsync(batch, default).AsTask().WaitAsync(2 * Limit)) switch
        {
            null => true,
            InvalidOperationException => false,
            var error => throw error
        };

    /// <summary>Send a batch. The inner task tells whether all of it arrived.</summary>
    private static async Task<Task<bool>> Send(SplunkSink sink, SinkEvent[] batch, CancellationToken token = default)
    {
        var missing = await sink.SendAsync(batch, token);
        return Arrived();
        async Task<bool> Arrived() => (await missing).Count == 0;
    }

    private IEnumerable<string> Received => _server.Indexed.Select(item => item.Id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEventKeepsItsTimeAndCarriesTheConfiguredNames(bool compress)
    {
        using var sink = Sink(compress: compress, index: "security");
        var item = Item();
        Assert.True(await Export(sink, item));

        var received = Assert.Single(_server.Indexed);
        Assert.Equal(("security", "super:security", "robots", "ROBOT-7"),
            (received.Index, received.Text("sourcetype"), received.Text("source"), received.Text("host")));
        // The time is a number of seconds with three decimals.
        Assert.Equal("1773915330.125", received.Json["time"]!.ToJsonString());
        Assert.Equal(Time, DateTime.UnixEpoch.AddMilliseconds((double)(1000 * decimal.Parse(received.Json["time"]!.ToJsonString(), CultureInfo.InvariantCulture))));
        // The record itself arrives unchanged.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(item.Properties["Record"]), received.Json["event"]));
        Assert.Equal(new[] { "app=Invoices ü", "dest=ROBOT-7", "event_id=" + _sent[0], "event_name=file.write", "event_outcome=Closed", "user=robot", "vendor_product=Super Activities" },
            received.Json["fields"]!.AsObject().Select(field => $"{field.Key}={field.Value}").Order(StringComparer.Ordinal));

        var post = Assert.Single(_server.Requests);
        Assert.Equal("Splunk " + HecServer.Token, post.Headers["Authorization"]);
        Assert.Equal(compress ? "gzip" : null, post.Headers.GetValueOrDefault("Content-Encoding"));
        Assert.False(post.Headers.ContainsKey("X-Splunk-Request-Channel"));
        Assert.Empty(Reports);
    }

    // The table of docs/splunk.md. In the CIM the Robot is the source of a request and the target of a change.
    [Fact]
    public void TheGuideListsEveryFieldAndTheMachineOfEveryEvent()
    {
        string[][] rows = [.. File.ReadAllLines(Path.Combine(Root, "splunk.md")).Where(line => line.StartsWith("| `")).Select(line => line.Split(" | "))];
        static string[] Names(string cell) => [.. cell.Trim('|', ' ').Split(", ").Select(name => name.Trim('`'))];
        var machines = rows.Where(row => row.Length == 5).SelectMany(row => Names(row[0]).Select(name => (Event: name, Field: Names(row[1])[0]))).ToArray();
        Assert.Equal(SecurityActivityMap.Defaults.Values.Concat(["ai.call", "ai.budget", "ai.usage", "mcp.invoke", "run.started", "run.completed", "run.faulted", "business", "test",
            CentralPolicy.RejectedKind, CentralPolicy.UnavailableKind, CentralPolicy.GapKind]).Distinct().Order(),
            machines.Select(row => row.Event).Order());

        var sent = new HashSet<string>();
        foreach (var (name, field) in machines)
        {
            string record = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                [SecurityRecord.Name] = name, [TelemetryConventions.HostName] = "ROBOT-7", [SecurityRecord.UserName] = "robot", [SecurityRecord.Outcome] = "Closed",
                [TelemetryConventions.ServiceName] = "Invoices", [TelemetryConventions.JobKey] = "job", [SecurityRecord.Prefix + "id"] = "id"
            });
            var json = JsonNode.Parse(new HecEncoder(null, "s", "s", null).Encode(new(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record }, Time)).Json)!;
            var fields = json["fields"]!.AsObject();
            Assert.Equal("ROBOT-7", (string?)fields[field]);
            Assert.NotEqual(fields.ContainsKey("src"), fields.ContainsKey("dest"));
            sent.UnionWith(fields.Select(item => item.Key));
        }
        Assert.Equal(sent.Order(), rows.Where(row => row is [_, _, "Yes |" or "No |"]).SelectMany(row => Names(row[0])).Order());
    }

    [Fact]
    public async Task ABatchIsSplitBeforeTheRequestLimit()
    {
        using var sink = Sink();
        Assert.True(await Export(sink, Items(40, size: 60_000)));
        Assert.Equal(_sent, Received);
        Assert.Equal(3, _server.Posts.Length);
        Assert.All(_server.Posts, post => Assert.InRange(post.Body.Length, 1, SplunkSink.MaxRequestBytes));
    }

    [Fact]
    public void SplittingCountsEncodedBytesAndKeepsALargeItemAlone()
    {
        static int[][] Split(params int[] sizes) => [.. SecurityHttp.Split(sizes, size => size, 10).Select(part => part.ToArray())];
        Assert.Empty(Split());
        Assert.Equal([[4, 6], [1]], Split(4, 6, 1));
        Assert.Equal([[4], [11], [10], [1]], Split(4, 11, 10, 1));
    }

    [Theory]
    [InlineData(408, null)]
    [InlineData(429, 26)]
    [InlineData(500, 8)]
    [InlineData(502, null)]
    [InlineData(503, 9)]
    [InlineData(504, null)]
    [InlineData(0, null)]
    public async Task ATemporaryFailureIsRepeatedWithoutAReport(int status, int? code)
    {
        _server.Faults.Enqueue(status == 0 ? "" : HecServer.Answer(status, code == null ? "" : $$"""{"text":"busy","code":{{code}}}"""));
        using var sink = Sink();
        Assert.True(await Export(sink, Items(3)));
        Assert.Equal(_sent, Received);
        Assert.Equal(2, _server.Posts.Length);
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task TheSinkWaitsAsLongAsTheServerAsksAlsoWithTheNextBatch()
    {
        using var sink = Sink(limits: Quick with { Batch = TimeSpan.FromMilliseconds(300) });
        _server.Faults.Enqueue(HecServer.Answer(503, headers: "Retry-After: 1\r\n"));
        Assert.False(await Export(sink, Item()));
        var second = Item();
        // Its own limit ends first, but it did not send anything either.
        Assert.False(await Export(sink, second));
        Assert.Single(_server.Posts);

        using var patient = Sink();
        _server.Faults.Enqueue(HecServer.Answer(429, headers: "Retry-After: 1\r\n"));
        Assert.True(await Export(patient, Item()));
        Assert.InRange(_server.Posts[2].At - _server.Posts[1].At, 900, 15_000);
    }

    [Fact]
    public async Task AServerThatStaysAwayIsReportedOnceAndEachBatchHasALimit()
    {
        // Windows needs two seconds to refuse a connection to a closed port, so this server is not on the network.
        int attempts = 0;
        using var sink = Scripted((_, _, _) => throw new HttpRequestException("synthetic " + ++attempts), Quick with { Batch = TimeSpan.FromMilliseconds(200) }, acknowledge: false);
        Assert.False(await Export(sink, Item()));
        Assert.False(await Export(sink, Item()));
        Assert.InRange(attempts, 2, 50);
        Assert.StartsWith("Splunk could not be reached.", Assert.Single(Reports));
    }

    [Fact]
    public async Task EventsArriveWhenTheServerComesBack()
    {
        _server.Stop();
        using var sink = Sink();
        var export = Export(sink, Items(3));
        await Task.Delay(100);
        Assert.False(export.IsCompleted);
        _server.Restart();
        Assert.True(await export);
        Assert.Equal(_sent, Received);
    }

    // The server said success and then nothing more. Nobody knows whether it took the events.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnAnswerThatEndsTooEarlyIsRepeated(bool acknowledge, bool stalls)
    {
        int posts = 0;
        using var sink = Scripted((request, body, _) => Task.FromResult(IsQuestion(request) ? Confirmed(body, _ => true)
            : ++posts == 1 ? new() { Content = new StreamContent(new Partial(stalls)) } : Accepted(0)), Quick, acknowledge, timeout: TimeSpan.FromMilliseconds(500));
        Assert.True(await Export(sink, Items(2)));
        Assert.Equal(2, posts);
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task AServerThatNeverFinishesItsAnswerIsReported()
    {
        using var sink = Scripted((_, _, _) => Task.FromResult<HttpResponseMessage>(new() { Content = new StreamContent(new Partial(false)) }),
            Quick with { Batch = TimeSpan.FromMilliseconds(500) }, acknowledge: false);
        Assert.False(await Export(sink, Item()));
        Assert.StartsWith("Splunk broke off its answer.", Assert.Single(Reports));
    }

    // A proxy or a sign-in page can answer every request with success.
    [Theory]
    [InlineData("<html>Sign in</html>", true)]
    [InlineData("", true)]
    [InlineData("""{"status":"ok"}""", false)]
    [InlineData("""{"text":"Success","code":"0"}""", false)]
    [InlineData("""{"text":"No data","code":5,"ackId":0}""", false)]
    [InlineData("""{"code":0,"ackId":0,"\ud800":0}""", true)]
    public async Task SuccessWithoutTheCodeOfACollectorIsNoDelivery(string answer, bool unreadable)
    {
        foreach (bool acknowledge in new[] { false, true })
        {
            int posts = 0;
            _reports.Clear();
            using var sink = Scripted((_, _, _) =>
            {
                posts++;
                return Task.FromResult(Reply(answer));
            }, Quick, acknowledge);
            Assert.False(await Export(sink, Items(2)));
            Assert.StartsWith("Splunk sent no usable answer", Assert.Single(Reports));
            // An unreadable answer can also be one that broke off. With acknowledgements a copy gets a clear one.
            Assert.Equal(acknowledge && unreadable ? 3 : 1, posts);
        }
    }

    [Theory]
    [InlineData("99999999-0000-0000-0000-000000000000", false, "HTTP 403, code 4")]
    [InlineData(HecServer.Token, true, "HTTP 403, code 1")]
    public async Task ARefusedTokenIsOneReportAndOneRequestPerBatch(string token, bool disabled, string reason)
    {
        _server.TokenDisabled = disabled;
        using var sink = Sink(token: token);
        for (int i = 0; i < 3; i++) Assert.False(await Export(sink, Items(40, size: 60_000)));
        string report = Assert.Single(Reports);
        Assert.StartsWith("Splunk refused the token", report);
        Assert.Contains(reason, report);
        Assert.DoesNotContain(token, report);
        Assert.Equal(3, _server.Posts.Length);

        // An administrator can repair it while a job runs.
        if (!disabled) return;
        _server.TokenDisabled = false;
        Assert.True(await Export(sink, Item()));
    }

    [Theory]
    [InlineData(false, "BGGG", 2)]
    [InlineData(false, "GGBGG", 2)]
    [InlineData(false, "GBSBGBS", 3)]
    [InlineData(false, "BB", 1)]
    [InlineData(true, "GGGB", 2)]
    [InlineData(true, "GBSBGBS", 3)]
    public async Task ARefusedIndexCostsOnlyItsOwnEvents(bool acknowledge, string order, int requests)
    {
        using var sink = Sink(acknowledge);
        Assert.False(await Export(sink, [.. order.Select(kind => Item(index: kind switch { 'B' => "unknown", 'S' => "security", _ => null }))]));
        Assert.Equal(_sent.Where((_, i) => order[i] != 'B').Order(), Received.Order());
        Assert.Contains("HTTP 400, code 7", Assert.Single(Reports));
        Assert.Equal(requests, _server.Posts.Length);
    }

    [Fact]
    public async Task OneRefusedIndexAmongManyCostsNoOther()
    {
        using var sink = Sink();
        for (int i = 0; i < 12; i++) _server.Indexes.Add("team" + i);
        _server.Indexes.Remove("team3");
        Assert.False(await Export(sink, [.. Enumerable.Range(0, 24).Select(i => Item(index: "team" + i % 12))]));
        Assert.Equal(_sent.Where((_, i) => i % 12 != 3).Order(), Received.Order());
        Assert.Equal(12, _server.Posts.Length);
        Assert.Single(Reports);
    }

    // A workflow could name a wrong index with every event on purpose.
    [Fact]
    public async Task ManyRefusedIndexesNeverCostAnEventForTheIndexOfTheOperator()
    {
        using var sink = Sink(index: "security");
        var batch = Enumerable.Range(0, 60).SelectMany(i => new[] { Item(size: 200_000, index: "unknown" + i), Item(size: 200_000) }).ToArray();
        Assert.False(await Export(sink, batch));
        Assert.Equal(_sent.Where((_, i) => i % 2 == 1), Received);
        // Four events fit into a request.
        Assert.Equal(15 + 10, _server.Posts.Length);
        Assert.Single(Reports);
    }

    // Splunk Enterprise 10.6 gives the kept events a number of their own. Without one they go out again.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task EventsBeforeARefusedOneAreConfirmedOrSentAgain(bool hidden, int copies)
    {
        _server.HideRefusedAcks = hidden;
        using var sink = Sink(acknowledge: true);
        var batch = Items(4);
        _server.Damaged = _sent[2];
        Assert.False(await Export(sink, batch));
        Assert.Equal([copies, copies, 0, 1], _sent.Select(id => Received.Count(item => item == id)));
        Assert.Contains("HTTP 400, code 6", Assert.Single(Reports));
    }

    // The counters of a run tell how many events are lost, not how many shared a batch with them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheRefusedEventsOfABatchCountAsFailed(bool acknowledge)
    {
        var pipeline = new SinkPipeline(Sink(acknowledge), SplunkSink.Options(Limit));
        var batch = new[] { Item(), Item(index: "unknown"), Item(), Item(), Item(), Item(index: "security") };
        _server.Damaged = _sent[3];
        Assert.All(batch, item => Assert.True(pipeline.TryEnqueuePrepared(item)));
        await Task.Run(pipeline.Dispose);
        Assert.Equal((4L, 2L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(_sent.Where((_, i) => i is not (1 or 3)).Order(), Received.Order());
        Assert.Equal(2, Reports.Count);
    }

    // Each index has a request of its own, and only one of them is ever confirmed.
    [Fact]
    public async Task OnlyTheUnconfirmedEventsOfABatchAreMissing()
    {
        var silent = new ConcurrentDictionary<long, bool>();
        using var sink = Scripted((request, body, _) =>
        {
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, id => !silent[id]));
            long id = Interlocked.Increment(ref _number);
            silent[id] = body.Contains("\"index\":\"security\"");
            return Task.FromResult(Accepted(id));
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(300) });
        var missing = await sink.SendAsync([Item(), Item(index: "security"), Item(), Item(index: "security")], default);
        Assert.Equal([1, 3], (await missing.WaitAsync(Limit)).Order());
    }

    // The time for a batch ends while its second request is on the way.
    [Fact]
    public async Task EventsWithoutAnAnswerAreMissing()
    {
        using var sink = Scripted(async (_, body, token) =>
        {
            if (body.Contains("\"index\":\"security\"")) await Task.Delay(Timeout.Infinite, token);
            return Reply("""{"code":0}""");
        }, Quick with { Batch = TimeSpan.FromMilliseconds(500) }, acknowledge: false);
        var missing = await sink.SendAsync([Item(index: "security"), Item(), Item(index: "security")], default);
        Assert.Equal([0, 2], (await missing.WaitAsync(Limit)).Order());
    }

    [Fact]
    public async Task ManyRefusedEventsEndTheRequestInsteadOfCausingOneEach()
    {
        using var sink = Sink();
        for (int i = 0; i < 40; i++) _server.Faults.Enqueue(HecServer.Answer(400, """{"text":"Invalid data format","code":6,"invalid-event-number":0}"""));
        Assert.False(await Export(sink, Items(40)));
        Assert.Equal(11, _server.Posts.Length);
        Assert.Single(Reports);
    }

    // Only four codes say that Splunk has kept the events before the one with the number.
    [Theory]
    [InlineData(400, """{"text":"no","code":6}""")]
    [InlineData(400, """{"text":"no","code":6,"invalid-event-number":-1}""")]
    [InlineData(400, """{"text":"no","code":6,"invalid-event-number":3}""")]
    [InlineData(400, """{"text":"no","code":"x","invalid-event-number":"y"}""")]
    [InlineData(400, """{"text":"no","code":"x","invalid-event-number":2}""")]
    [InlineData(400, """{"text":"no","invalid-event-number":2}""")]
    [InlineData(400, """{"text":"no","code":5,"invalid-event-number":2}""")]
    [InlineData(400, """{"text":"no","code":7,"invalid-event-number":2}""")]
    [InlineData(404, """{"text":"no","code":6,"invalid-event-number":2}""")]
    [InlineData(400, "<html>private</html>")]
    [InlineData(400, "[]")]
    public async Task AnUnclearRefusalIsFinal(int status, string answer)
    {
        foreach (bool acknowledge in new[] { false, true })
        {
            _reports.Clear();
            int posts = _server.Posts.Length;
            _server.Faults.Enqueue(HecServer.Answer(status, answer));
            using var sink = Sink(acknowledge);
            Assert.Equal([0, 1, 2], (await (await sink.SendAsync(Items(3), default)).WaitAsync(Limit)).Order());
            Assert.Equal(posts + 1, _server.Posts.Length);
            Assert.DoesNotContain("private", Assert.Single(Reports));
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(15)]
    public async Task ARefusalThatNamesAnEventCostsOnlyThisOne(int code)
    {
        _server.Faults.Enqueue(HecServer.Answer(400, $$"""{"text":"no","code":{{code}},"invalid-event-number":1}"""));
        using var sink = Sink();
        Assert.Equal([1], await (await sink.SendAsync(Items(3), default)).WaitAsync(Limit));
        Assert.Equal([_sent[2]], Received);
        Assert.Contains($"(HTTP 400, code {code})", Assert.Single(Reports));
    }

    [Fact]
    public async Task AcknowledgedEventsArriveOnce()
    {
        using var sink = Sink(acknowledge: true);
        _server.IndexingPaused = true;
        var export = Export(sink, Items(40, size: 60_000));
        await Until(() => _server.Requests.Count(request => !request.IsEvents) > 1);
        Assert.False(export.IsCompleted);
        _server.ResumeIndexing();
        Assert.True(await export);

        Assert.Equal(_sent, Received);
        Assert.Single(_server.Requests.Select(request => request.Headers["X-Splunk-Request-Channel"]).Distinct());
        Assert.Empty(Reports);
    }

    // The refused event has no number. The ones behind it go out again and wait for theirs.
    [Fact]
    public async Task EventsBehindARefusedOneAreConfirmedLater()
    {
        using var sink = Sink(acknowledge: true);
        _server.IndexingPaused = true;
        var batch = Items(3);
        _server.Damaged = _sent[0];
        var export = Export(sink, batch);
        await Until(() => _server.Requests.Count(request => !request.IsEvents) > 1);
        Assert.False(export.IsCompleted);
        _server.ResumeIndexing();
        Assert.False(await export);
        Assert.Equal(_sent[1..], Received);
        Assert.Contains("HTTP 400, code 6", Assert.Single(Reports));
    }

    // The indexer has answered with success and stops before it wrote anything.
    [Fact]
    public async Task EventsThatAStoppedIndexerForgotAreSentAgainAndNoneIsLost()
    {
        using var sink = Sink(acknowledge: true);
        _server.IndexingPaused = true;
        // Two of three requests arrive before the stop, the last one after it.
        int accepted = 0;
        _server.OnAccepted = () =>
        {
            if (++accepted != 2) return;
            _server.Stop();
            _server.IndexingPaused = false;
            _server.Restart();
        };
        Assert.True(await Export(sink, Items(40, size: 60_000)));
        Assert.Equal(_sent.Order(), Received.Distinct().Order());
        Assert.All(Received.GroupBy(id => id), copies => Assert.InRange(copies.Count(), 1, 2));
        Assert.Empty(Reports);

        // Later batches still use acknowledgements and arrive once.
        Assert.True(await Export(sink, Item()));
        Assert.Single(Received, id => id == _sent[^1]);
    }

    // The wait can end while a question is on its way. That is no failure of the server.
    [Fact]
    public async Task AWaitThatEndsDuringAQuestionBlamesOnlyTheMissingAcknowledgement()
    {
        int posts = 0;
        using var sink = Scripted(async (request, _, token) =>
        {
            if (IsQuestion(request)) await Task.Delay(Timeout.Infinite, token);
            posts++;
            return Accepted(0);
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(50), Answer = TimeSpan.FromMilliseconds(20) });
        Assert.False(await Export(sink, Item()));
        Assert.Equal(3, posts);
        Assert.Contains("did not confirm", Assert.Single(Reports));
    }

    // A job has only a few seconds at its end. No question may use them up.
    [Fact]
    public async Task AStalledQuestionHoldsUpNoNewEvents()
    {
        using var stop = new CancellationTokenSource();
        var asked = Signal();
        int posts = 0;
        using var sink = Scripted(async (request, _, token) =>
        {
            if (!IsQuestion(request)) return Accepted(posts++);
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }, Quick with { Answer = Limit });
        var first = await Send(sink, [Item()], stop.Token);
        await asked.Task.WaitAsync(Limit);
        var second = await Send(sink, [Item()], stop.Token).WaitAsync(Limit / 4);
        Assert.Equal(2, posts);
        stop.Cancel();
        Assert.All(await Task.WhenAll(first, second).WaitAsync(Limit), Assert.False);
    }

    // The copy of an old request can wait for minutes until the server takes it.
    [Fact]
    public async Task AStalledCopyHoldsUpNeitherNewEventsNorTheirAcknowledgement()
    {
        var copied = Signal();
        var release = Signal();
        string? channel = null;
        int first = 0, others = 0;
        using var sink = Scripted(async (request, body, _) =>
        {
            channel ??= Channel(request);
            if (IsQuestion(request)) return Confirmed(body, _ => Channel(request) != channel);
            if (!body.Contains(_sent[0])) return Accepted(others++);
            if (++first == 1) return Accepted(0);
            copied.TrySetResult();
            await release.Task;
            return Accepted(0);
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(50) });
        var old = await Send(sink, [Item()], default);
        await copied.Task.WaitAsync(Limit);
        for (int i = 0; i < 3; i++)
        {
            var next = await Send(sink, [Item()], default).WaitAsync(Limit / 4);
            Assert.True(await next.WaitAsync(Limit / 4));
        }
        Assert.False(old.IsCompleted);
        release.SetResult();
        Assert.True(await old.WaitAsync(Limit));
        Assert.Equal((2, 3), (first, others));
        Assert.Empty(Reports);
    }

    // The wait after a failure belongs to the request that failed. The server did not ask for it.
    [Fact]
    public async Task ACopyThatFailsMakesNoNewEventWait()
    {
        using var stop = new CancellationTokenSource();
        var failed = Signal();
        int first = 0;
        using var sink = Scripted((request, body, _) =>
        {
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, _ => false));
            if (!body.Contains(_sent[0]) || ++first == 1) return Task.FromResult(Accepted(0));
            failed.TrySetResult();
            throw new HttpRequestException("synthetic");
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(50) }, firstWaitMs: 60_000);
        var old = await Send(sink, [Item()], stop.Token);
        await failed.Task.WaitAsync(Limit);
        await Task.Delay(100);
        var next = await Send(sink, [Item()], stop.Token).WaitAsync(Limit / 4);
        stop.Cancel();
        Assert.All(await Task.WhenAll(old, next).WaitAsync(Limit), Assert.False);
    }

    // Only one channel knows a number. If a question there gets no answer, the others still get theirs.
    [Fact]
    public async Task AStalledQuestionHoldsUpNoOtherChannel()
    {
        using var stop = new CancellationTokenSource();
        string? stalled = null;
        int posts = 0;
        using var sink = Scripted(async (request, body, token) =>
        {
            stalled ??= Channel(request);
            if (IsQuestion(request))
            {
                if (Channel(request) == stalled) await Task.Delay(Timeout.Infinite, token);
                return Confirmed(body, _ => true);
            }
            // After a broken connection the next attempt uses a new channel.
            return ++posts == 2 ? throw new HttpRequestException("synthetic") : Accepted(7);
        }, Quick with { Answer = Limit, Acknowledge = 4 * Limit });
        var old = await Send(sink, [Item()], stop.Token);
        var next = await Send(sink, [Item()], stop.Token);
        Assert.True(await next.WaitAsync(Limit / 4));
        Assert.False(old.IsCompleted);
        stop.Cancel();
        Assert.False(await old.WaitAsync(Limit));
    }

    // The two endpoints can be busy on their own. Each one waits only for itself.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWaitThatOneEndpointAsksForDoesNotHoldBackTheOther(bool question)
    {
        using var stop = new CancellationTokenSource();
        var refused = Signal();
        int posts = 0;
        using var sink = Scripted((request, body, _) =>
        {
            bool late = !IsQuestion(request) && body.Contains(_sent[^1]) && _sent.Count == 2;
            if (question ? IsQuestion(request) : late)
            {
                refused.TrySetResult();
                return Task.FromResult(Busy());
            }
            // The first request has its acknowledgement as soon as the second one has to wait.
            return Task.FromResult(IsQuestion(request) ? Confirmed(body, _ => refused.Task.IsCompleted) : Accepted(posts++));
        }, Quick with { Answer = Limit });
        var first = await Send(sink, [Item()], stop.Token);
        if (question) await refused.Task.WaitAsync(Limit);
        var second = Send(sink, [Item()], stop.Token);
        if (question) await second.WaitAsync(Limit / 4);
        else Assert.True(await first.WaitAsync(Limit / 4));
        Assert.Equal(question ? 2 : 1, posts);
        stop.Cancel();
        Assert.False(await (await second.WaitAsync(Limit)).WaitAsync(Limit));
        Assert.Equal(!question, await first.WaitAsync(Limit));
    }

    // Events that follow one another faster than the first question must not put it off.
    [Fact]
    public async Task ASequenceOfRequestsIsAskedAboutBeforeItEnds()
    {
        using var sink = Sink(acknowledge: true, limits: Quick with { FirstPoll = TimeSpan.FromMilliseconds(200), LastPoll = TimeSpan.FromMilliseconds(200) });
        for (long end = Environment.TickCount64 + (long)Limit.TotalMilliseconds; !_server.Requests.Any(request => !request.IsEvents); await Task.Delay(10))
        {
            Assert.True(Environment.TickCount64 < end);
            await Send(sink, [Item()], default);
        }
    }

    // Request 0 still waits while 1 and 2 have their acknowledgement. The next number is 1 again.
    [Fact]
    public async Task ANumberThatDoesNotGrowShowsThatTheIndexerForgotEarlierRequests()
    {
        var numbers = new Queue<long>([0, 1, 2, 1]);
        string? channel = null;
        using var sink = Scripted((request, body, _) =>
        {
            channel ??= Channel(request);
            bool old = Channel(request) == channel;
            return Task.FromResult(IsQuestion(request) ? Confirmed(body, id => !old || id > 0) : Accepted(old ? numbers.Dequeue() : 0));
        }, Quick with { Acknowledge = 4 * Limit });
        var results = new List<Task<bool>>();
        for (int i = 0; i < 3; i++) results.Add(await Send(sink, [Item()], default));
        Assert.All(await Task.WhenAll(results.Skip(1)).WaitAsync(Limit), Assert.True);
        await Task.Delay(100);
        Assert.False(results[0].IsCompleted);
        results.Add(await Send(sink, [Item()], default));
        Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.True);
    }

    // Without working acknowledgements a missing one is no reason for a copy. A restart is.
    [Fact]
    public async Task ARestartIsAReasonForACopyAlsoWithoutWorkingAcknowledgements()
    {
        var numbers = new ConcurrentDictionary<string, long>();
        var copies = new ConcurrentDictionary<string, int>();
        bool restarted = false;
        using var sink = Scripted((request, body, _) =>
        {
            // A confirmation before the copy would show that acknowledgements work.
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, _ => _sent.Count > 1 && copies.GetValueOrDefault(_sent[1]) > 1));
            copies.AddOrUpdate(_sent.Single(body.Contains), 1, (_, count) => count + 1);
            return Task.FromResult(Accepted(restarted ? 0 : numbers.AddOrUpdate(Channel(request), 1, (_, last) => last + 1)));
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(800) });
        Assert.False(await Export(sink, Item()));
        var forgotten = await Send(sink, [Item()], default);
        restarted = true;
        var next = await Send(sink, [Item()], default);
        Assert.All(await Task.WhenAll(forgotten, next).WaitAsync(Limit), Assert.True);
        Assert.Equal([3, 2, 1], _sent.Select(id => copies[id]));
    }

    // At the end of a job no later request can show the restart. The broken connection is the only sign.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABrokenConnectionIsAReasonForACopyAlsoWithoutWorkingAcknowledgements(bool question)
    {
        var numbers = new ConcurrentDictionary<string, long>();
        var copies = new ConcurrentDictionary<string, int>();
        int breaks = 0;
        using var sink = Scripted((request, body, _) =>
        {
            if (IsQuestion(request) == question && Interlocked.Exchange(ref breaks, 0) == 1) throw new HttpRequestException("synthetic");
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, _ => _sent.Count > 1 && copies.GetValueOrDefault(_sent[1]) > 1));
            copies.AddOrUpdate(_sent.Single(body.Contains), 1, (_, count) => count + 1);
            return Task.FromResult(Accepted(numbers.AddOrUpdate(Channel(request), 0, (_, last) => last + 1)));
        }, Quick with { Acknowledge = TimeSpan.FromMilliseconds(800) });
        Assert.False(await Export(sink, Item()));
        var last = await Send(sink, [Item()]);
        Volatile.Write(ref breaks, 1);
        var next = question ? last : await Send(sink, [Item()]);
        Assert.All(await Task.WhenAll(last, next).WaitAsync(Limit), Assert.True);
        Assert.Equal((3, 2), (copies[_sent[0]], copies[_sent[1]]));
    }

    // A copy can be on its way until the time of its own batch is over. An older batch ends before that.
    [Fact]
    public async Task AStalledCopyDoesNotExtendTheTimeOfAnOlderBatch()
    {
        int posts = 0;
        using var sink = Scripted(async (request, body, token) =>
        {
            if (IsQuestion(request)) return Confirmed(body, _ => false);
            if (body.Contains(_sent[0])) return Accepted(5);
            if (++posts > 1) await Task.Delay(Timeout.Infinite, token);
            // Nobody can read this answer, so the events go out again.
            return Reply("<");
        }, Quick with { Batch = TimeSpan.FromSeconds(2), Acknowledge = 4 * Limit });
        var old = await Send(sink, [Item()], default);
        await Task.Delay(1000);
        var next = await Send(sink, [Item()], default);
        Assert.False(await old.WaitAsync(Limit));
        Assert.False(next.IsCompleted);
        Assert.False(await next.WaitAsync(Limit));
        Assert.Equal(2, posts);
    }

    // While one copy is stuck, the limit in memory still removes the oldest events that wait. Then nothing may hold them.
    [Fact]
    public async Task AStalledCopyKeepsNoOtherEventsInMemory()
    {
        using var stop = new CancellationTokenSource();
        var stuck = Signal();
        using var sink = Scripted(async (request, body, token) =>
        {
            if (IsQuestion(request)) return Confirmed(body, _ => false);
            if (!_sent.Take(2).Any(body.Contains)) return Accepted(Interlocked.Increment(ref _number));
            if (Interlocked.Increment(ref _number) <= 2) return Reply("<");
            stuck.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }, Quick with { Batch = 4 * Limit, FirstPoll = TimeSpan.FromMilliseconds(200), Acknowledge = 4 * Limit });
        var first = await Send(sink, [Item()], stop.Token);
        var second = await Send(sink, [Item()], stop.Token);
        var events = Waiting(sink, 1);
        await stuck.Task.WaitAsync(Limit);
        Assert.True(events.IsAlive);
        var large = await Send(sink, Items(300, size: 60_000), stop.Token);
        Assert.False(await second.WaitAsync(Limit));
        Assert.False(first.IsCompleted);
        await Until(() =>
        {
            GC.Collect();
            return !events.IsAlive;
        });
        stop.Cancel();
        Assert.All(await Task.WhenAll(first, large).WaitAsync(Limit), Assert.False);
    }

    // A question without an answer still names the requests that the limit in memory has removed.
    [Fact]
    public async Task AStalledQuestionKeepsNoEventsInMemory()
    {
        using var stop = new CancellationTokenSource();
        var stuck = Signal();
        using var sink = Scripted(async (request, _, token) =>
        {
            if (!IsQuestion(request)) return Accepted(Interlocked.Increment(ref _number));
            stuck.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }, Quick with { Batch = 4 * Limit, Acknowledge = 4 * Limit, Answer = 4 * Limit });
        var first = await Send(sink, [Item()], stop.Token);
        await stuck.Task.WaitAsync(Limit);
        var events = Waiting(sink, 0);
        Assert.True(events.IsAlive);
        var large = await Send(sink, Items(300, size: 60_000), stop.Token);
        Assert.False(await first.WaitAsync(Limit));
        await Until(() =>
        {
            GC.Collect();
            return !events.IsAlive;
        });
        stop.Cancel();
        Assert.False(await large.WaitAsync(Limit));
    }

    private long _number;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Waiting(SplunkSink sink, int index)
    {
        var waiting = (System.Collections.IEnumerable)typeof(SplunkSink).GetField("_waiting", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        object request = waiting.Cast<object>().ElementAt(index);
        return new(request.GetType().GetField("_events", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(request));
    }

    // After a restart nobody has noticed, the next request gets the number 0 again. An acknowledgement that comes before
    // the answer to this request can belong to either of the two, and Splunk gives it only once. An answer without a number
    // does not tell which of them has it.
    [Theory]
    [InlineData(200, """{"text":"Success","code":0,"ackId":1}""", 1, 1)]
    [InlineData(200, """{"text":"Success","code":0,"ackId":0}""", 2, 2)]
    [InlineData(200, "<", 2, 2)]
    [InlineData(0, "", 2, 2)]
    [InlineData(200, """{"text":"Success","code":0}""", 2, 1)]
    [InlineData(200, """{"text":"HEC is healthy","code":17}""", 2, 1)]
    [InlineData(400, """{"text":"Invalid data format","code":6}""", 2, 1)]
    [InlineData(400, "<", 2, 1)]
    [InlineData(400, """{"text":"Invalid data format","code":6,"invalid-event-number":0}""", 1, 1)]
    // With these codes Splunk says that it did not take the request.
    [InlineData(429, """{"text":"HEC queue at capacity","code":26}""", 1, 2)]
    [InlineData(503, """{"text":"Server is busy","code":9}""", 1, 2)]
    [InlineData(503, """{"text":"Server is shutting down","code":23}""", 1, 2)]
    // Splunk does not know, or a proxy answers that can have handed over the request.
    [InlineData(500, """{"text":"Internal server error","code":8}""", 2, 2)]
    [InlineData(500, "", 2, 2)]
    [InlineData(503, """{"text":"Success","code":0}""", 2, 2)]
    [InlineData(503, """{"text":"A code of a later version","code":99}""", 2, 2)]
    [InlineData(408, "", 2, 2)]
    [InlineData(429, "slow down", 2, 2)]
    [InlineData(502, "<html>", 2, 2)]
    [InlineData(503, "upstream connect error or disconnect/reset before headers", 2, 2)]
    [InlineData(503, """{"message":"no healthy upstream"}""", 2, 2)]
    [InlineData(504, "", 2, 2)]
    public async Task AnAcknowledgementWaitsForTheAnswerToTheNextRequest(int status, string answer, int oldCopies, int newCopies)
    {
        var confirmed = Signal();
        var release = Signal();
        var others = new ConcurrentDictionary<string, long>();
        string? channel = null;
        int first = 0, second = 0;
        bool next = false;
        using var sink = Scripted(async (request, body, _) =>
        {
            channel ??= Channel(request);
            if (IsQuestion(request))
            {
                var answer = Confirmed(body, _ => next || Channel(request) != channel);
                if (next) confirmed.TrySetResult();
                return answer;
            }
            if (body.Contains(_sent[0])) first++;
            else second++;
            if (Channel(request) != channel) return Accepted(others.AddOrUpdate(Channel(request), 0, (_, last) => last + 1));
            // Only the first attempt fails.
            if (second != 1) return Accepted(second == 0 ? 0 : 1);
            next = true;
            await release.Task;
            return status > 0 ? Reply(answer, status) : throw new HttpRequestException("synthetic");
        }, Quick with { Acknowledge = 4 * Limit });
        var old = await Send(sink, [Item()], default);
        var sending = Send(sink, [Item()], default);
        await confirmed.Task.WaitAsync(Limit);
        await Task.Delay(100);
        Assert.False(old.IsCompleted);
        release.SetResult();
        Assert.True(await old.WaitAsync(Limit));
        // Splunk did not take the new event, or it said that it confirms nothing.
        bool arrives = answer.Contains("ackId") || newCopies == 2;
        Assert.Equal(arrives, await (await sending.WaitAsync(Limit)).WaitAsync(Limit));
        Assert.Equal((oldCopies, newCopies), (first, second));
        Assert.Equal(arrives ? 0 : 1, Reports.Count);
    }

    // A direct connection breaks when Splunk stops. Behind a proxy the connection stays, and only an answer shows the same.
    [Theory]
    [InlineData(false, 503, """{"text":"Server is shutting down","code":23}""", true)]
    [InlineData(true, 503, """{"text":"Server is shutting down","code":23}""", true)]
    [InlineData(false, 502, "<html>", true)]
    [InlineData(false, 503, "no healthy upstream", true)]
    [InlineData(true, 502, "", true)]
    [InlineData(true, 503, "<html>", true)]
    // Splunk is there, or it is only slow.
    [InlineData(false, 503, """{"text":"Server is busy","code":9}""", false)]
    [InlineData(false, 500, """{"text":"Internal server error","code":8}""", false)]
    [InlineData(false, 429, "slow down", false)]
    [InlineData(false, 504, "", false)]
    [InlineData(true, 503, """{"text":"Server is busy","code":9}""", false)]
    [InlineData(true, 504, "", false)]
    public async Task AnAnswerCanBeASignOfARestart(bool question, int status, string answer, bool copied)
    {
        int posts = 0, waiting = 0, questions = 0;
        bool failed = false, stopped = false;
        var others = new ConcurrentDictionary<string, long>();
        string? channel = null;
        using var sink = Scripted((request, body, _) =>
        {
            channel ??= Channel(request);
            if (IsQuestion(request))
            {
                if (stopped) questions++;
                // Splunk has written the first request and has forgotten the second one.
                if (!question || !stopped || failed) return Task.FromResult(Confirmed(body, id => Channel(request) != channel || id == 0));
                failed = true;
                return Task.FromResult(Reply(answer, status));
            }
            posts++;
            if (_sent.Count > 1 && body.Contains(_sent[1])) waiting++;
            if (question || !stopped || failed) return Task.FromResult(Accepted(Channel(request) == channel ? posts - 1 : others.AddOrUpdate(Channel(request), 0, (_, last) => last + 1)));
            failed = true;
            return Task.FromResult(Reply(answer, status));
        }, Quick with { Acknowledge = 4 * Limit });
        Assert.True(await (await Send(sink, [Item()], default)).WaitAsync(Limit));
        var second = await Send(sink, [Item()], default);
        stopped = true;
        if (!question) _ = await Send(sink, [Item()], default);
        if (copied) Assert.True(await second.WaitAsync(Limit));
        else
        {
            await Until(() => questions > 5);
            Assert.False(second.IsCompleted);
        }
        Assert.True(failed);
        Assert.Equal(copied ? 2 : 1, waiting);
    }

    // A channel without news is asked less and less often. New events can have another channel, and the job can end after them.
    [Theory]
    [InlineData(502, "<html>")]
    [InlineData(503, """{"text":"Server is shutting down","code":23}""")]
    [InlineData(504, "")]
    [InlineData(0, "")]
    public async Task ANewRequestBringsTheQuestionsOfOlderChannelsForward(int status, string answer)
    {
        string? first = null;
        bool fails = false;
        var questions = new ConcurrentQueue<bool>();
        var numbers = new ConcurrentDictionary<string, long>();
        using var sink = Scripted((request, body, _) =>
        {
            string channel = Channel(request);
            first ??= channel;
            if (IsQuestion(request))
            {
                questions.Enqueue(channel == first);
                return Task.FromResult(Confirmed(body, id => channel == first && id == 0));
            }
            if (!fails) return Task.FromResult(Accepted(numbers.AddOrUpdate(channel, 0, (_, last) => last + 1)));
            fails = false;
            questions.Clear();
            return status > 0 ? Task.FromResult(Reply(answer, status)) : throw new HttpRequestException("synthetic");
        }, Quick with { Acknowledge = 4 * Limit, LastPoll = Limit });
        Assert.True(await (await Send(sink, [Item()], default)).WaitAsync(Limit));
        questions.Clear();
        _ = await Send(sink, [Item()], default);
        // The next question is more than a second away now.
        await Until(() => questions.Count >= 7);
        fails = true;
        _ = await Send(sink, [Item()], default);
        // The new channel has a wait of 150 milliseconds before its fourth question. Both share one loop, so a busy machine slows both.
        await Until(() => questions.Count(older => !older) >= 4);
        Assert.Contains(true, questions);
    }

    [Theory]
    [InlineData(503, "no healthy upstream")]
    [InlineData(0, "")]
    public async Task ASignOfARestartBringsEveryQuestionForward(int status, string answer)
    {
        string? first = null;
        bool unclear = false, fails = false, failed = false;
        int copies = 0;
        var questions = new ConcurrentQueue<bool>();
        var numbers = new ConcurrentDictionary<string, long>();
        using var sink = Scripted(async (request, body, _) =>
        {
            string channel = Channel(request);
            first ??= channel;
            if (!IsQuestion(request))
            {
                if (_sent.Count > 1 && body.Contains(_sent[1])) copies++;
                if (!unclear) return Accepted(numbers.AddOrUpdate(channel, 0, (_, last) => last + 1));
                // A reason for a second channel.
                unclear = false;
                questions.Clear();
                return Reply("", 504);
            }
            questions.Enqueue(channel == first);
            if (channel == first) return Confirmed(body, id => id == 0);
            if (!fails) return Confirmed(body, _ => failed);
            fails = false;
            // The first channel can have its question at the same time. This is the one after it.
            await Task.Delay(100, CancellationToken.None);
            failed = true;
            return status > 0 ? Reply(answer, status) : throw new HttpRequestException("synthetic");
        }, Quick with { Acknowledge = 4 * Limit, LastPoll = Limit });
        Assert.True(await (await Send(sink, [Item()], default)).WaitAsync(Limit));
        var second = await Send(sink, [Item()], default);
        unclear = true;
        var third = await Send(sink, [Item()], default);
        await Until(() => questions.Count(older => older) >= 7 && questions.Count(older => !older) >= 7);
        fails = true;
        await Until(() => failed);
        // The next question would be more than two seconds away. The loop of the sink has the same waits.
        for (int i = 0; i < 40 && copies < 2; i++) await Task.Delay(10);
        Assert.Equal(2, copies);
        Assert.All(await Task.WhenAll(second, third).WaitAsync(Limit), Assert.True);
    }

    // The same accident, but the answer to a question from before the restart is late. It arrives when the next request
    // already has the number 0.
    [Fact]
    public async Task ALateAnswerConfirmsNoLaterRequestWithTheSameNumber()
    {
        var asked = Signal();
        var release = Signal();
        var others = new ConcurrentDictionary<string, long>();
        var copies = new ConcurrentDictionary<string, int>();
        string? channel = null;
        using var sink = Scripted(async (request, body, _) =>
        {
            channel ??= Channel(request);
            bool old = Channel(request) == channel;
            if (IsQuestion(request))
            {
                bool late = old && asked.TrySetResult();
                if (late) await release.Task;
                // The new indexer has not written the later request yet.
                return Confirmed(body, _ => late || !old);
            }
            copies.AddOrUpdate(_sent.Single(body.Contains), 1, (_, count) => count + 1);
            return Accepted(old ? 0 : others.AddOrUpdate(Channel(request), 0, (_, last) => last + 1));
        }, Quick with { Answer = Limit, Acknowledge = 4 * Limit });
        var first = await Send(sink, [Item()], default);
        await asked.Task.WaitAsync(Limit);
        var second = await Send(sink, [Item()], default);
        release.SetResult();
        Assert.All(await Task.WhenAll(first, second).WaitAsync(Limit), Assert.True);
        Assert.Equal([2, 2], _sent.Select(id => copies[id]));
        Assert.Empty(Reports);
    }

    // Without acknowledgements nobody notices the same accident. The guide says so.
    [Fact]
    public async Task WithoutAcknowledgementsAStoppedIndexerLosesWhatItAccepted()
    {
        using var sink = Sink();
        _server.IndexingPaused = true;
        Assert.True(await Export(sink, Item()));
        _server.Stop();
        Assert.Empty(Received);
    }

    [Fact]
    public async Task MissingAcknowledgementsDoNotMultiplyEveryLaterBatch()
    {
        _server.AcksForgotten = true;
        using var sink = Sink(acknowledge: true, limits: Quick with { Acknowledge = TimeSpan.FromMilliseconds(500) });
        Assert.False(await Export(sink, Item()));
        Assert.Equal(3, Received.Count());
        // Every attempt has a channel of its own.
        Assert.Equal(3, _server.Posts.Select(post => post.Headers["X-Splunk-Request-Channel"]).Distinct().Count());
        for (int i = 0; i < 3; i++) Assert.False(await Export(sink, Item()));
        Assert.Equal(6, Received.Count());
        Assert.Contains("did not confirm", Assert.Single(Reports));

        // As soon as one is confirmed, the sink trusts the mechanism again.
        _server.AcksForgotten = false;
        Assert.True(await Export(sink, Item()));
        _server.AcksForgotten = true;
        Assert.False(await Export(sink, Item()));
        Assert.Equal(3, Received.Count(id => id == _sent[^1]));
    }

    [Theory]
    [InlineData(true, HecServer.Token, "does not acknowledge events for this token")]
    [InlineData(false, HecServer.AckToken, "requires acknowledgements for this token")]
    public async Task AModeThatDoesNotMatchTheTokenIsReported(bool acknowledge, string token, string reason)
    {
        using var sink = Sink(acknowledge, token: token);
        for (int i = 0; i < 2; i++) Assert.False(await Export(sink, Item()));
        Assert.Contains(reason, Assert.Single(Reports));
        // Splunk accepted the events in the first case. They must not arrive again.
        Assert.Equal(acknowledge ? _sent : [], Received);
    }

    [Fact]
    public async Task AnAcknowledgementThatIsTurnedOffDuringTheWaitEndsIt()
    {
        using var sink = Sink(acknowledge: true);
        _server.OnAccepted = () => _server.Faults.Enqueue(HecServer.Answer(400, """{"text":"ACK is disabled","code":14}"""));
        Assert.False(await Export(sink, Item()));
        Assert.Single(_server.Posts);
        Assert.Single(Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationEndsEveryWait(bool acknowledge)
    {
        using var stop = new CancellationTokenSource();
        using var sink = Sink(acknowledge, limits: Quick with { Acknowledge = Limit });
        if (acknowledge) _server.IndexingPaused = true;
        else _server.Faults.Enqueue(HecServer.Answer(503, headers: "Retry-After: 60\r\n"));
        var export = sink.ExportAsync([Item()], stop.Token).AsTask();
        await Until(() => _server.Posts.Length == 1);
        Assert.False(export.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAsync<InvalidOperationException>(() => export.WaitAsync(Limit));
        await Assert.ThrowsAsync<OperationCanceledException>(() => sink.ExportAsync([Item()], stop.Token).AsTask());
        Assert.Single(_server.Posts);
        Assert.Single(Reports);
    }

    /// <summary>A pipeline with the limits of a real job.</summary>
    private SinkPipeline Pipeline(int flushSeconds = 30, SplunkSink.Limits? limits = null, bool patient = false) =>
        new(Sink(acknowledge: true, limits: limits ?? new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(2),
            TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)), patient: patient), SplunkSink.Options(TimeSpan.FromSeconds(flushSeconds)));

    // Splunk takes the events and only warns with these codes. Another copy would make its queue longer.
    [Theory]
    [InlineData(24, false)]
    [InlineData(25, false)]
    [InlineData(24, true)]
    [InlineData(25, true)]
    public async Task EventsThatSplunkTakesNearItsLimitAreDelivered(int code, bool acknowledge)
    {
        int posts = 0;
        bool indexed = false;
        using var sink = Scripted((request, body, _) =>
        {
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, _ => Volatile.Read(ref indexed)));
            posts++;
            return Task.FromResult(Reply($$"""{"text":"close to its limit","code":{{code}},"ackId":0}"""));
        }, Quick with { Acknowledge = Limit }, acknowledge);
        var result = await Send(sink, [Item()]);
        if (acknowledge)
        {
            await Task.Delay(100);
            Assert.False(result.IsCompleted);
            Volatile.Write(ref indexed, true);
        }
        Assert.True(await result.WaitAsync(Limit));
        Assert.Equal(1, posts);
        Assert.StartsWith($"Splunk accepted security events but is close to its capacity limit (HTTP 200, code {code}).", Assert.Single(Reports));
    }

    // A proxy can damage an answer. One damaged answer must not cost all events that wait.
    [Theory]
    [InlineData("""{"acks":{"0":false},"acks":{"0":false}}""")]
    [InlineData("""{"acks":{"0":false,"0":false}}""")]
    [InlineData("""{"acks":{"0":true,"\ud800":true}}""")]
    [InlineData("""{"acks":{"x":true,"-0":true,"99999999999999999999":true}}""")]
    [InlineData("""{"acks":[0]}""")]
    [InlineData("[0]")]
    [InlineData("{")]
    public async Task ADamagedAnswerToAQuestionEndsNoWait(string answer)
    {
        int posts = 0, questions = 0;
        using var sink = Scripted((request, body, _) => Task.FromResult(!IsQuestion(request) ? Accepted(posts++)
            : Interlocked.Increment(ref questions) == 1 ? Reply(answer) : Confirmed(body, _ => true)), Quick with { Acknowledge = Limit });
        var first = await Send(sink, [Item()]);
        var second = await Send(sink, [Item()]);
        Assert.All(await Task.WhenAll(first, second).WaitAsync(Limit), Assert.True);
        Assert.Equal(2, posts);
        Assert.InRange(questions, 2, int.MaxValue);
        Assert.Empty(Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANameThatAppearsTwiceInAnAnswerIsNoError(bool acknowledge)
    {
        using var sink = Scripted((request, body, _) => Task.FromResult(IsQuestion(request) ? Confirmed(body, _ => true)
            : Reply("""{"code":5,"code":0,"ackId":7,"ackId":0}""")), Quick, acknowledge);
        Assert.True(await Export(sink, Item()));
        Assert.Empty(Reports);
    }

    // The Robot log can stall. That is no reason to keep new events from a healthy server.
    [Fact]
    public async Task AStalledRobotLogHoldsUpNoNewEvents()
    {
        var logging = Signal();
        using var stalled = new ManualResetEventSlim();
        int posts = 0;
        using var sink = Scripted((request, body, _) => Task.FromResult(IsQuestion(request) ? Confirmed(body, id => id > 0) : Accepted(posts++)),
            Quick with { Batch = TimeSpan.FromSeconds(1), Acknowledge = Limit }, logging: () =>
            {
                logging.TrySetResult();
                stalled.Wait(4 * Limit);
            });
        try
        {
            var expired = await Send(sink, [Item()]);
            await logging.Task.WaitAsync(Limit);
            // Without the lock, a new batch goes out and gets its acknowledgement.
            Assert.True(await await Task.Run(() => Send(sink, [Item()])).WaitAsync(Limit));
            Assert.False(await expired.WaitAsync(Limit));
            Assert.Empty(_reports);
            stalled.Set();
            Assert.Contains("did not confirm", Assert.Single(Reports));
        }
        finally { stalled.Set(); }
    }

    // Each of these answers is worth a warning. Neither the rest of the batch nor its result nor the next one waits for the
    // Robot log. The first two rows give the next batch the same warning.
    [Theory]
    [InlineData(false, 200, """{"text":"Success","code":24,"ackId":ID}""", 2)]
    [InlineData(true, 200, """{"text":"Success","code":24,"ackId":ID}""", 2)]
    [InlineData(false, 400, """{"text":"Invalid data format","code":6,"invalid-event-number":0}""", 1)]
    [InlineData(true, 400, """{"text":"Invalid data format","code":6,"invalid-event-number":0}""", 1)]
    [InlineData(false, 503, "", 2)]
    [InlineData(true, 503, "", 2)]
    public async Task AWarningHoldsUpNoEvent(bool acknowledge, int status, string answer, int times)
    {
        using var stalled = new ManualResetEventSlim();
        var bodies = new ConcurrentQueue<string>();
        using var sink = Scripted((request, body, _) =>
        {
            if (IsQuestion(request)) return Task.FromResult(Confirmed(body, _ => true));
            bodies.Enqueue(body);
            return Task.FromResult(bodies.Count <= times ? Reply(answer.Replace("ID", $"{bodies.Count}"), status) : Accepted(bodies.Count));
        }, Quick with { Acknowledge = Limit }, acknowledge, logging: () => stalled.Wait(4 * Limit));
        try
        {
            var first = await Task.Run(() => Send(sink, [Item(), Item()])).WaitAsync(Limit);
            Assert.True(await (await Task.Run(() => Send(sink, [Item()])).WaitAsync(Limit)).WaitAsync(Limit));
            Assert.Contains(_sent[1], status == 200 ? bodies.First() : bodies.ElementAt(times));
            Assert.Contains(_sent[2], bodies.Last());
            Assert.Equal(status != 400, await first.WaitAsync(Limit));
            Assert.Empty(_reports);
            stalled.Set();
            Assert.Single(Reports);
        }
        finally { stalled.Set(); }
    }

    // The run can end with its sinks, so they wait for the last warnings, but not for a Robot log that hangs.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARobotLogThatHangsKeepsNoSinkAlive(bool acknowledge)
    {
        using var stalled = new ManualResetEventSlim();
        var pipeline = new SinkPipeline(Scripted((request, body, _) => Task.FromResult(IsQuestion(request) ? Confirmed(body, _ => true)
            : body.Contains(_sent[1]) ? Reply("""{"text":"Incorrect index","code":7,"invalid-event-number":1}""", 400) : Accepted(0)),
            Quick, acknowledge, logging: () => stalled.Wait(4 * Limit)), SplunkSink.Options(TimeSpan.FromMilliseconds(500)));
        try
        {
            foreach (var item in new[] { Item(), Item(index: "unknown") }) Assert.True(pipeline.TryEnqueuePrepared(item));
            await Task.Run(pipeline.Dispose).WaitAsync(Limit);
            Assert.Equal((1L, 1L), (pipeline.ExportedCount, pipeline.FailedCount));
            await pipeline.Completion.WaitAsync(Limit);
            Assert.Empty(_reports);
        }
        finally { stalled.Set(); }
        Assert.Single(Reports);
    }

    // The numbers of a channel must arrive in order, so its requests follow each other. Here each batch goes out twice, and
    // the watcher can end after every fourth one.
    [Fact]
    public async Task CopiesOfDifferentBatchesNeverOverlap()
    {
        var seen = new ConcurrentDictionary<string, bool>();
        int posts = 0, active = 0, copies = 0, overlaps = 0;
        using var sink = Scripted(async (request, body, _) =>
        {
            if (IsQuestion(request)) return Confirmed(body, _ => true);
            if (seen.TryAdd(body, true)) return Reply("<");
            if (Interlocked.Increment(ref active) > 1) Interlocked.Increment(ref overlaps);
            Interlocked.Increment(ref copies);
            await Task.Delay(5);
            int id = Interlocked.Increment(ref posts);
            Interlocked.Decrement(ref active);
            return Accepted(id);
        }, Quick with { Batch = Limit });
        for (int i = 0; i < 20; i++)
        {
            var results = new List<Task<bool>>();
            for (int batch = 0; batch < 4; batch++) results.Add(await Send(sink, [Item()]));
            Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.True);
            await Task.Delay(Quick.FirstPoll * 1.5);
        }
        Assert.Equal((80, 0), (copies, overlaps));
    }

    // Copies have a channel of their own. The number of a new request shows the restart, but only on its own channel.
    [Fact]
    public async Task ARestartThatOneChannelShowsIsAReasonForACopyOnTheOther()
    {
        _server.IndexingPaused = true;
        using var sink = Sink(acknowledge: true, limits: Quick with { Acknowledge = 4 * Limit });
        // Without a readable answer the first events go out again at once.
        _server.Faults.Enqueue(HecServer.Answer(200, "<"));
        var results = new List<Task<bool>> { await Send(sink, [Item()]) };
        await Until(() => _server.Posts.Length == 2);
        results.Add(await Send(sink, [Item()]));
        Assert.Equal(3, _server.Posts.Select(request => request.Headers["X-Splunk-Request-Channel"]).Distinct().Count());
        _server.Forget();
        _server.IndexingPaused = false;
        results.Add(await Send(sink, [Item()]));
        Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.True);
        // A question on its way can take the acknowledgement of the last request, because it also asks for that number.
        Assert.Equal(_sent, Received.Distinct().OrderBy(_sent.IndexOf));
        Assert.All(_sent.SkipLast(1), id => Assert.Single(Received, id));
        // On an old channel, the copies would have numbers of older requests too.
        string[] channels = [.. _server.Posts.Select(request => request.Headers["X-Splunk-Request-Channel"])];
        Assert.Empty(channels.Skip(4).Intersect(channels.Take(4)));
        Assert.Empty(Reports);
    }

    // The other channel can show the same restart later. That is no reason for copies of what came after it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARestartThatBrokeAConnectionCountsOnlyOnce(bool copyOnItsWay)
    {
        SinkEvent first = Item(), copied = Item(), broken = Item(), later = Item();
        var release = Signal();
        var numbers = new ConcurrentDictionary<string, long>();
        var posts = new ConcurrentDictionary<string, int>();
        bool indexed = true;
        string? channel = null;
        int questions = 0;
        using var sink = Scripted(async (request, body, _) =>
        {
            if (IsQuestion(request))
            {
                if (Channel(request) == Volatile.Read(ref channel)) Interlocked.Increment(ref questions);
                return Confirmed(body, _ => Volatile.Read(ref indexed));
            }
            int item = _sent.FindIndex(body.Contains);
            bool again = posts.AddOrUpdate(_sent[item], 1, (_, count) => count + 1) > 1;
            switch (item)
            {
                // Without a readable answer these two go out again on the channel for copies.
                case 0 or 1 when !again: return Reply("<");
                case 1: await release.Task.WaitAsync(Limit); break;
                case 2 when !again:
                    numbers.Clear();
                    throw new HttpRequestException("synthetic");
                case 3: Volatile.Write(ref channel, Channel(request)); break;
            }
            return Accepted(numbers.AddOrUpdate(Channel(request), 0, (_, last) => last + 1));
        }, Quick with { Acknowledge = 4 * Limit });
        Assert.True(await Export(sink, first));
        Volatile.Write(ref indexed, false);

        if (!copyOnItsWay) release.SetResult();
        var results = new List<Task<bool>>();
        foreach (var item in copyOnItsWay ? new[] { copied, broken, later } : [broken, later, copied])
        {
            results.Add(await Send(sink, [item]));
            if (item == copied) await Until(() => posts[_sent[1]] == 2);
        }
        release.TrySetResult();
        await Task.Delay(50);
        int asked = Volatile.Read(ref questions);
        await Until(() => Volatile.Read(ref questions) > asked + 3);
        Volatile.Write(ref indexed, true);
        Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.True);
        Assert.Equal(1, posts[_sent[3]]);
        Assert.Empty(Reports);
    }

    // The first batch has no acknowledgement when the job ends. That must not keep the later ones from Splunk.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryEventIsSentAtOnceAlthoughNothingIsConfirmed(bool slow)
    {
        if (slow) _server.IndexingPaused = true;
        else _server.AcksForgotten = true;
        var pipeline = Pipeline(flushSeconds: 3);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(pipeline.TryEnqueuePrepared(Item()));
            await Until(() => _server.Posts.Length == i + 1);
        }
        for (int i = 0; i < 2; i++) Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Task.Run(pipeline.Dispose);
        await pipeline.Completion.WaitAsync(Limit);
        _server.ResumeIndexing();
        Assert.Equal(_sent, Received);
        Assert.Equal((0L, 5L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Contains("did not confirm", Assert.Single(Reports));
    }

    [Fact]
    public async Task SlowIndexingDelaysOnlyTheEndOfTheJob()
    {
        _server.IndexingPaused = true;
        var pipeline = Pipeline();
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => _server.Posts.Length == 1);
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        var end = Task.Run(pipeline.Dispose);
        await Until(() => _server.Posts.Length == 2);
        Assert.False(end.IsCompleted);
        Assert.Equal(0, pipeline.ExportedCount);
        _server.ResumeIndexing();
        await end.WaitAsync(Limit);
        Assert.Equal((2L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(_sent, Received);
        Assert.Empty(Reports);
    }

    // The acknowledgement would be missing for two minutes. The broken connection or a repeated number shows it at once.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ARestartShortlyBeforeTheEndOfTheJobLosesNothing(bool seen, bool patient)
    {
        _server.IndexingPaused = true;
        var pipeline = Pipeline(patient: patient);
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => _server.Posts.Length == 1);
        _server.Stop();
        _server.IndexingPaused = false;
        if (seen) await Task.Delay(400);
        _server.Restart();
        for (int i = 0; i < 2; i++) Assert.True(pipeline.TryEnqueuePrepared(Item()));
        long start = Environment.TickCount64;
        await Task.Run(pipeline.Dispose);
        Assert.InRange(Environment.TickCount64 - start, 0, 25_000);
        Assert.Equal((3L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(_sent.Order(), Received.Distinct().Order());
        // A question that waits for its connection reaches the restarted server. The number in its answer can then mean the
        // first request or a later one, so the later events go out once more.
        Assert.InRange(Received.Count(), 3, patient || OperatingSystem.IsWindows() ? 5 : 3);
    }

    // After an outage the wait for the next attempt is longer than the end of a job.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACollectorThatJustCameBackGetsTheEventsBeforeTheJobEnds(bool acknowledge)
    {
        int posts = 0;
        var pipeline = new SinkPipeline(Scripted((request, body, _) => Task.FromResult(
            IsQuestion(request) ? Confirmed(body, _ => true) : Interlocked.Increment(ref posts) == 1 ? Reply("", 502) : Accepted(0)),
            Quick, acknowledge, firstWaitMs: 60_000), SplunkSink.Options(TimeSpan.FromSeconds(10)));
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => Volatile.Read(ref posts) == 1);
        await Task.Run(() => SinkShutdown.Drain([pipeline], ends: true)).WaitAsync(Limit);
        Assert.Equal((1L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(2, posts);
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task TheEndOfTheJobIsNoReasonToIgnoreTheWaitThatSplunkAsksFor()
    {
        int posts = 0;
        var pipeline = new SinkPipeline(Scripted((_, _, _) => Task.FromResult(Interlocked.Increment(ref posts) == 1 ? Busy() : Accepted(0)), Quick),
            SplunkSink.Options(TimeSpan.FromSeconds(2)));
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => Volatile.Read(ref posts) == 1);
        await Task.Run(pipeline.Dispose).WaitAsync(Limit);
        await pipeline.Completion.WaitAsync(Limit);
        Assert.Equal((0L, 1L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(1, posts);
    }

    /// <summary>A request whose first attempt fails. It waits at least 15 seconds by itself.</summary>
    private (SecurityHttp Http, Task<SecurityHttp.Reply> Sending, ConcurrentQueue<long> Attempts) Waiting(Func<HttpResponseMessage> failure, CancellationToken limit = default)
    {
        var attempts = new ConcurrentQueue<long>();
        var http = Client(new HttpClient(new Script((_, _, _) =>
        {
            attempts.Enqueue(Environment.TickCount64);
            return Task.FromResult(attempts.Count == 1 ? failure() : Accepted(0));
        })), firstWaitMs: 60_000);
        var sending = http.PostAsync(new("http://localhost"), "{}"u8.ToArray(), compress: false, static (_, _) => Task.CompletedTask, limit);
        // The first attempt has no reason to wait, so the pause has begun when the call returns.
        Assert.Single(attempts);
        Assert.False(sending.IsCompleted);
        return (http, sending, attempts);
    }

    // What the server asked for still counts, here with two seconds.
    [Theory]
    [InlineData(0, SecurityHttp.HurriedWaitMs)]
    [InlineData(2, 2_000)]
    public async Task AHintEndsAPauseThatHasBegun(int asked, int shortest)
    {
        var (http, sending, attempts) = Waiting(() =>
        {
            var reply = Reply("", 502);
            if (asked > 0) reply.Headers.RetryAfter = new(TimeSpan.FromSeconds(asked));
            return reply;
        });
        http.Hurry(Environment.TickCount64 + (long)Limit.TotalMilliseconds);
        Assert.True((await sending.WaitAsync(Limit)).Accepted);
        Assert.InRange(attempts.Last() - attempts.First(), shortest - 100, 10_000);
    }

    // The caller of the hint can also be gone at once.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHintEndsNeitherThePauseThatTheServerAskedForNorOneThatNobodyWaitsFor(bool asked)
    {
        using var stop = new CancellationTokenSource();
        var (http, sending, attempts) = Waiting(asked ? Busy : static () => Reply("", 502), stop.Token);
        http.Hurry(Environment.TickCount64 + (long)Limit.TotalMilliseconds);
        if (!asked) http.Hurry(0);
        await Task.Delay(SecurityHttp.HurriedWaitMs + 500);
        Assert.Single(attempts);
        stop.Cancel();
        Assert.Null((await sending.WaitAsync(Limit)).Status);
    }

    // The server can ask one request for a longer wait while another one already waits.
    [Fact]
    public async Task ALongerWaitHoldsBackARequestThatAlreadyWaits()
    {
        static HttpResponseMessage Later(int seconds)
        {
            var reply = Reply("", 503);
            reply.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
            return reply;
        }
        var slow = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new ConcurrentQueue<long>();
        var http = Client(new HttpClient(new Script((_, _, _) =>
        {
            attempts.Enqueue(Environment.TickCount64);
            return attempts.Count switch { 1 => slow.Task, 2 => Task.FromResult(Later(1)), _ => Task.FromResult(Accepted(0)) };
        })), firstWaitMs: 1);
        Task<SecurityHttp.Reply> Send() => http.PostAsync(new("http://localhost"), "{}"u8.ToArray(), compress: false, static (_, _) => Task.CompletedTask, default);
        var (first, second) = (Send(), Send());
        long asked = Environment.TickCount64;
        slow.SetResult(Later(3));
        Assert.All(await Task.WhenAll(first, second).WaitAsync(Limit), reply => Assert.True(reply.Accepted));
        Assert.Equal(4, attempts.Count);
        Assert.All(attempts.Skip(2), time => Assert.InRange(time - asked, 2_900, long.MaxValue));
    }

    // The queue of the events stands still during this call.
    [Fact]
    public async Task TheHintAboutAWaitingCallerDoesNotWaitForTheAcknowledgements()
    {
        using var sink = Scripted((_, _, _) => Task.FromResult(Accepted(0)), Quick);
        var gate = typeof(SplunkSink).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        Task hint;
        lock (gate)
        {
            hint = Task.Run(() => sink.Hurry(Environment.TickCount64 + 1_000));
            Assert.True(hint.Wait(Limit));
        }
        await hint;
    }

    // The pauses between the questions grow, from 0.4 to 3.2 seconds here. The job can end during a long one, or the pauses
    // can grow so long while the end already waits.
    [Theory]
    [InlineData(3, 0, 3)]
    [InlineData(1, 3, 5)]
    public async Task AConfirmationBeforeTheEndOfTheJobIsNotMissed(int before, int during, int flushSeconds)
    {
        int posts = 0, questions = 0;
        bool indexed = false;
        var pipeline = new SinkPipeline(Scripted((request, body, _) =>
        {
            if (!IsQuestion(request)) return Task.FromResult(Accepted(Interlocked.Increment(ref posts) - 1));
            var answer = Confirmed(body, _ => Volatile.Read(ref indexed));
            Interlocked.Increment(ref questions);
            return Task.FromResult(answer);
        }, Quick with { Acknowledge = Limit, FirstPoll = TimeSpan.FromMilliseconds(400), LastPoll = Limit }),
            SplunkSink.Options(TimeSpan.FromSeconds(flushSeconds)));
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => Volatile.Read(ref questions) == before);
        if (during == 0) Volatile.Write(ref indexed, true);
        var end = Task.Run(pipeline.Dispose);
        await Until(() => Volatile.Read(ref questions) >= before + during);
        Volatile.Write(ref indexed, true);
        await end.WaitAsync(Limit);
        Assert.Equal((1L, 0L), (pipeline.ExportedCount, pipeline.FailedCount));
        Assert.Equal(1, posts);
        Assert.Empty(Reports);
    }

    // A flush in the middle of a job must not leave the sink asking all the time.
    [Fact]
    public async Task ThePausesBetweenTheQuestionsGrowAgainAfterAFlush()
    {
        var times = new ConcurrentQueue<long>();
        var pipeline = new SinkPipeline(Scripted((request, body, _) =>
        {
            if (!IsQuestion(request)) return Task.FromResult(Accepted(0));
            times.Enqueue(Environment.TickCount64);
            return Task.FromResult(Confirmed(body, _ => false));
        }, Quick with { Acknowledge = 4 * Limit, FirstPoll = TimeSpan.FromMilliseconds(200), LastPoll = Limit }), SplunkSink.Options(TimeSpan.FromSeconds(1)));
        Assert.True(pipeline.TryEnqueuePrepared(Item()));
        await Until(() => times.Count >= 2);
        // It lasts long enough for the sink to notice it.
        Assert.False(pipeline.Flush());
        int asked = times.Count;
        // From 0.2 seconds on, each pause is twice as long as the one before. While somebody waits, none is longer than one second.
        await Until(() => times.Skip(asked).Zip(times.Skip(asked + 1), static (first, next) => next - first).Any(static pause => pause >= 1.5 * SecurityHttp.HurriedWaitMs));
        pipeline.Dispose();
    }

    // A short flush can end before the sink looks at the hint.
    [Fact]
    public async Task AHintWhoseCallerIsGoneChangesNothing()
    {
        var times = new ConcurrentQueue<long>();
        using var sink = Scripted((request, body, _) =>
        {
            if (!IsQuestion(request)) return Task.FromResult(Accepted(0));
            times.Enqueue(Environment.TickCount64);
            return Task.FromResult(Confirmed(body, _ => false));
        }, Quick with { Acknowledge = Limit, FirstPoll = TimeSpan.FromMilliseconds(500), LastPoll = Limit });
        await Send(sink, [Item()], default);
        await Until(() => times.Count == 2);
        lock (typeof(SplunkSink).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!)
        {
            sink.Hurry(Environment.TickCount64 + 1_000);
            sink.Hurry(0);
        }
        await Until(() => times.Count == 3);
        // The pauses are 0.5, 1 and 2 seconds long.
        Assert.InRange(times.ElementAt(2) - times.ElementAt(1), 1_500, long.MaxValue);
    }

    // While nothing is confirmed, one batch tests the acknowledgements. Copies of all others would only multiply them.
    [Fact]
    public async Task OnlyOneBatchIsRepeatedUntilAnythingIsConfirmed()
    {
        _server.AcksForgotten = true;
        using var sink = Sink(acknowledge: true, limits: Quick with { Acknowledge = TimeSpan.FromMilliseconds(600) });
        var results = new List<Task<bool>>();
        for (int i = 0; i < 4; i++) results.Add(await Send(sink, [Item()], default));
        Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.False);
        Assert.Equal([3, 1, 1, 1], _sent.Select(id => Received.Count(item => item == id)));

        // The same start, but the copy is confirmed. Then the others are worth a copy too.
        _server.AcksForgotten = false;
        Assert.True(await Export(sink, Item()));
        _server.AcksForgotten = true;
        results.Clear();
        for (int i = 0; i < 3; i++) results.Add(await Send(sink, [Item()], default));
        _server.AcksForgotten = false;
        Assert.All(await Task.WhenAll(results).WaitAsync(Limit), Assert.True);
        Assert.Equal([2, 2, 2], _sent.TakeLast(3).Select(id => Received.Count(item => item == id)));
    }

    [Fact]
    public async Task UnconfirmedEventsHaveALimitInMemory()
    {
        _server.IndexingPaused = true;
        using var sink = Sink(acknowledge: true, limits: Quick with { Acknowledge = Limit });
        var first = await Send(sink, Items(100, size: 60_000), default);
        var second = await Send(sink, Items(100, size: 60_000), default);
        Assert.Empty(Reports);
        var third = await Send(sink, Items(100, size: 60_000), default);
        // The oldest events have arrived in Splunk. Super only stops asking about them.
        await Until(() => !_reports.IsEmpty);
        Assert.Contains("did not confirm", Assert.Single(Reports));
        _server.ResumeIndexing();
        Assert.False(await first.WaitAsync(Limit));
        Assert.True(await second.WaitAsync(Limit));
        Assert.True(await third.WaitAsync(Limit));
        Assert.Equal(_sent, Received);
    }

    // The limit also counts for a batch that is larger on its own.
    [Fact]
    public async Task OneLargeBatchHasTheSameLimitInMemory()
    {
        _server.IndexingPaused = true;
        using var sink = Sink(acknowledge: true, limits: Quick with { Acknowledge = Limit });
        var large = await Send(sink, Items(300, size: 60_000), default);
        await Until(() => !_reports.IsEmpty);
        Assert.Contains("did not confirm", Assert.Single(Reports));
        _server.ResumeIndexing();
        Assert.False(await large.WaitAsync(Limit));
        Assert.Equal(_sent, Received);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (long end = Environment.TickCount64 + (long)Limit.TotalMilliseconds; !condition(); await Task.Delay(5))
            Assert.True(Environment.TickCount64 < end);
    }
}
