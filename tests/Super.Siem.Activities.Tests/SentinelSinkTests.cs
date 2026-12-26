using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Shared;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>The sink alone against a model of the Logs Ingestion API.</summary>
public sealed class SentinelSinkTests : IDisposable
{
    private readonly AzureServer _server = new();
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
        foreach (string secret in new[] { AzureServer.Token, AzureServer.IdentityHeader, AzureServer.Rule, "127.0.0.1", "synthetic-detail" })
            Assert.All(Reports, line => Assert.DoesNotContain(secret, line));
    }

    private SentinelSink Sink(string rule = AzureServer.Rule, TimeSpan? limit = null)
    {
        var profile = OutboundHttp.Resolve(new RunConfiguration(environment: _ => null, machine: () => new Dictionary<string, string>())).Profile;
        var credential = new AzureCredential(profile, new HttpClient { Timeout = Limit })
        {
            Variable = name => name switch { "IDENTITY_ENDPOINT" => _server.Address + "/msi/token", "IDENTITY_HEADER" => AzureServer.IdentityHeader, _ => null }
        };
        var address = new Uri($"{_server.Address}/dataCollectionRules/{rule}/streams/{SentinelSettings.DefaultStream}?api-version=2023-01-01");
        var http = new SecurityHttp(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }), "Microsoft Sentinel", (message, _) => _reports.Enqueue(message), firstWaitMs: 10);
        _clients.Add(http);
        return new(new(address, "https://monitor.azure.com", credential), http, limit ?? Limit);
    }

    private SinkEvent Item(int size = 0)
    {
        string id = Guid.NewGuid().ToString();
        _sent.Add(id);
        var record = new JsonObject
        {
            [Security + "time"] = "2026-03-19T10:15:30.1250000Z", [Security + "id"] = id, [SecurityRecord.Name] = "business",
            [TelemetryConventions.ServiceName] = "Invoices ü", [TelemetryConventions.PropertyPrefix + "Padding"] = new string('x', size)
        };
        return new(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, DateTime.UtcNow);
    }

    private SinkEvent[] Items(int count, int size = 0) => [.. Enumerable.Range(0, count).Select(_ => Item(size))];

    /// <summary>Whether the sink reports the batch as delivered.</summary>
    private static async Task<bool> Export(SentinelSink sink, params SinkEvent[] batch) =>
        await Record.ExceptionAsync(() => sink.ExportAsync(batch, default).AsTask().WaitAsync(2 * Limit)) switch
        {
            null => true,
            InvalidOperationException => false,
            var error => throw error
        };

    [Fact]
    public async Task ABatchIsSplitBeforeTheLimitOfACallAndCompressed()
    {
        using var sink = Sink();
        // Rows without padding have the same size, so one more byte in each would not fit.
        Assert.True(await Export(sink, Items(70, 60_000)));
        Assert.Equal(_sent, _server.Ids);
        Assert.Equal(5, _server.Posts.Length);
        Assert.All(_server.Posts, post =>
        {
            Assert.Equal("gzip", post.Headers["Content-Encoding"]);
            Assert.InRange(post.Body.Length, 1, SentinelSink.MaxRequestBytes);
        });
        // The token serves every request.
        Assert.Single(_server.Tokens);
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task ACallCanUseTheWholeLimit()
    {
        using var sink = Sink();
        int row = SentinelRow.Encode(Item()).Length, half = (SentinelSink.MaxRequestBytes - 3) / 2 - row;
        _sent.Clear();
        Assert.True(await Export(sink, Items(2, half)));
        Assert.Equal(SentinelSink.MaxRequestBytes - 1, Assert.Single(_server.Posts).Body.Length);
        Assert.True(await Export(sink, Items(2, half + 1)));
        Assert.Equal(3, _server.Posts.Length);
        Assert.Equal(_sent, _server.Ids);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(0)]
    public async Task ATemporaryFailureIsRepeatedWithoutAReport(int status)
    {
        _server.Faults.Enqueue(status == 0 ? "" : AzureServer.Answer(status, """{"error":{"code":"x","message":"synthetic-detail"}}"""));
        using var sink = Sink();
        Assert.True(await Export(sink, Items(3)));
        Assert.Equal(_sent, _server.Ids);
        Assert.Equal(2, _server.Posts.Length);
        Assert.Empty(Reports);
    }

    [Fact]
    public async Task TheSinkWaitsAsLongAsAzureAsks()
    {
        _server.Faults.Enqueue(AzureServer.Answer(429, headers: "Retry-After: 1\r\n"));
        using var sink = Sink();
        long start = Environment.TickCount64;
        Assert.True(await Export(sink, Items(1)));
        Assert.InRange(Environment.TickCount64 - start, 900, 15_000);
    }

    [Fact]
    public async Task TheSinkWaitsAsLongAsTheTokenServiceAsks()
    {
        _server.TokenFaults.Enqueue(AzureServer.Answer(429, headers: "Retry-After: 2\r\n"));
        using var sink = Sink();
        // The end of a run shortens the own waits of a request, and not one that a server asked for.
        sink.Hurry(Environment.TickCount64 + 60_000);
        long start = Environment.TickCount64;
        Assert.True(await Export(sink, Items(1)));
        // Without an upper limit, because a busy machine only makes it longer.
        Assert.True(Environment.TickCount64 - start >= 1900);
        Assert.Equal((2, 1), (_server.Tokens.Length, _server.Posts.Length));
    }

    [Fact]
    public async Task AWaitForATokenHoldsBackTheOtherRequests()
    {
        _server.TokenFaults.Enqueue(AzureServer.Answer(503, headers: "Retry-After: 600\r\n"));
        using var sink = Sink(limit: TimeSpan.FromSeconds(4));
        Assert.False(await Export(sink, Items(1)));
        Assert.False(await Export(sink, Items(1)));
        Assert.Single(_server.Tokens);
        Assert.Empty(_server.Posts);
        Assert.Contains("returned HTTP 503", Reports.First());
    }

    [Theory]
    [InlineData(400, "refused the format")]
    [InlineData(401, "refused the token")]
    [InlineData(403, "Monitoring Metrics Publisher")]
    [InlineData(404, "does not know the data collection rule")]
    [InlineData(413, "refused the size")]
    [InlineData(418, "refused security events")]
    // Only 204 is an answer of the API. A proxy with a sign-in page sends 200.
    [InlineData(200, "sent no usable answer")]
    [InlineData(202, "sent no usable answer")]
    public async Task AFinalAnswerIsReportedOnceAndNeverRepeated(int status, string reason)
    {
        using var sink = Sink();
        for (int i = 0; i < 2; i++)
        {
            _server.Faults.Enqueue(AzureServer.Answer(status, """{"error":{"code":"x","message":"synthetic-detail"}}"""));
            Assert.False(await Export(sink, Items(1)));
        }
        Assert.Equal(2, _server.Posts.Length);
        string report = Assert.Single(Reports);
        Assert.StartsWith("Microsoft Sentinel ", report);
        Assert.Contains(reason, report);
        if (status >= 300) Assert.Contains($"(HTTP {status})", report);
        Assert.Empty(_server.Rows);
        // The next batch can get through.
        Assert.True(await Export(sink, Items(1)));
    }

    [Theory]
    [InlineData(400, 3)]
    [InlineData(413, 3)]
    [InlineData(403, 1)]
    [InlineData(404, 1)]
    public async Task OneRefusedRequestStopsTheBatchOnlyIfAllWouldBeRefused(int status, int requests)
    {
        _server.Faults.Enqueue(AzureServer.Answer(status));
        using var sink = Sink();
        Assert.False(await Export(sink, Items(3, 600_000)));
        Assert.Equal(requests, _server.Posts.Length);
        Assert.Equal(_sent.Skip(1).Take(requests - 1), _server.Ids);
    }

    [Fact]
    public async Task AMissingRoleAndAWrongRuleAreToldApart()
    {
        _server.RoleActive = false;
        using (var sink = Sink()) Assert.False(await Export(sink, Items(1)));
        using (var sink = Sink("dcr-other")) Assert.False(await Export(sink, Items(1)));
        Assert.Collection(Reports, first => Assert.Contains("30 minutes", first), second => Assert.Contains("RuleId", second));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(0)]
    public async Task AnIdentityEndpointThatIsNotReadyIsAskedAgain(int status)
    {
        // HttpClient itself repeats a GET request on a connection that closes without an answer.
        int faults = status == 0 ? 15 : 3;
        for (int i = 0; i < faults; i++) _server.TokenFaults.Enqueue(status == 0 ? "" : AzureServer.Answer(status, "synthetic-detail"));
        using var sink = Sink();
        Assert.True(await Export(sink, Items(1)));
        Assert.Equal((faults + 1, 1), (_server.Tokens.Length, _server.Posts.Length));
        string report = Assert.Single(Reports);
        Assert.Contains("there is no token", report);
        Assert.Contains(status == 0 ? "did not answer. Super repeats" : $"returned HTTP {status}. Super repeats", report);
    }

    [Theory]
    [InlineData(400, "", "HTTP 400")]
    [InlineData(200, "<html>", "sent no usable answer")]
    [InlineData(200, """{"access_token":"bad token\r\nX: y","expires_in":"3600"}""", "sent no usable answer")]
    public async Task WithoutATokenNothingIsSent(int status, string body, string reason)
    {
        _server.TokenFaults.Enqueue(AzureServer.Answer(status, body));
        using var sink = Sink();
        Assert.False(await Export(sink, Items(1)));
        Assert.Empty(_server.Posts);
        Assert.Contains(reason, Assert.Single(Reports));
    }

    [Fact]
    public async Task AzureThatStaysAwayIsReportedOnceAndEachBatchHasALimit()
    {
        for (int i = 0; i < 1000; i++) _server.Faults.Enqueue(AzureServer.Answer(503));
        using var sink = Sink(limit: TimeSpan.FromMilliseconds(400));
        Assert.False(await Export(sink, Items(1)));
        Assert.False(await Export(sink, Items(1)));
        Assert.Contains("returned HTTP 503", Assert.Single(Reports));
        _server.Faults.Clear();
        Assert.True(await Export(sink, Items(1)));
    }

    [Fact]
    public async Task ACanceledFlushEndsAtOnce()
    {
        for (int i = 0; i < 1000; i++) _server.Faults.Enqueue(AzureServer.Answer(503, headers: "Retry-After: 60\r\n"));
        using var sink = Sink();
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sink.ExportAsync(Items(1), stop.Token).AsTask().WaitAsync(Limit));
        await Assert.ThrowsAsync<OperationCanceledException>(() => sink.ExportAsync(Items(1), stop.Token).AsTask());
        Assert.Single(_server.Posts);
    }

    // The pipeline counts what the sink could not deliver.
    [Fact]
    public void LostEventsAreCounted()
    {
        _server.RoleActive = false;
        using var pipeline = new SinkPipeline(Sink(), SentinelSink.Options(Limit));
        foreach (var item in Items(5)) Assert.True(pipeline.TryEnqueue(item));
        pipeline.Flush();
        Assert.Equal((5, 0, 5), (pipeline.AcceptedCount, pipeline.ExportedCount, pipeline.FailedCount));
    }

    [Fact]
    public async Task EveryFieldArrivesInItsColumnWithItsExactValue()
    {
        var schema = JsonNode.Parse(Schema)!["properties"]!.AsObject();
        var record = new JsonObject();
        foreach (var column in SentinelRow.Columns.Where(column => !column.Field.EndsWith('*')))
            record[column.Field] = column.Type switch
            {
                "long" => 9007199254740991, "real" => 1.5, "boolean" => true, "datetime" => "2026-03-19T10:15:30.1234567Z", _ => "value of " + column.Field
            };
        Assert.Equal(schema.Count, record.Count);
        record[TelemetryConventions.ArgumentPrefix + "AssetName"] = "InvoicePortal";
        record[TelemetryConventions.PropertyPrefix + "Region"] = "West";
        record["io.github.marius_bughiu.super.later.field"] = "of a newer record";
        using var sink = Sink();
        Assert.True(await Export(sink, new SinkEvent(SecurityRecord.Name, new Dictionary<string, string> { ["Record"] = record.ToJsonString() }, DateTime.UtcNow)));

        var row = Assert.Single(_server.Rows);
        Assert.Equal(SentinelRow.Columns.Select(column => column.Name).Order(), row.Select(field => field.Key).Order());
        foreach (var column in SentinelRow.Columns.Where(column => !column.Field.EndsWith('*')))
            Assert.Equal(record[column.Field]!.ToJsonString(), row[column.Name]!.ToJsonString());
        Assert.Equal("""{"AssetName":"InvoicePortal"}""", row["ActivityArguments"]!.ToJsonString());
        Assert.Equal("""{"Region":"West"}""", row["Properties"]!.ToJsonString());
        Assert.Equal("""{"io.github.marius_bughiu.super.later.field":"of a newer record"}""", row["AdditionalFields"]!.ToJsonString());
    }
}
