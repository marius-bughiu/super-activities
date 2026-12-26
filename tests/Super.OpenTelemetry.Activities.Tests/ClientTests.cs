using System.Diagnostics;
using System.Net.Http.Headers;
using Super.Extensions;
using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class ClientTests
{
    private static readonly byte[] Body = [1, 2, 3];
    // The shortest wait that the client accepts, so that repeated attempts stay fast.
    private const string RetrySoon = "Retry-After: 0\r\n";

    private static OtlpClient Client(string address, params (string Name, string Value)[] variables)
    {
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", address), .. variables])!;
        return new(OutboundHttp.Resolve(null).For(settings.Endpoint).CreateClient(), settings);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(202)]
    [InlineData(204)]
    public async Task ASuccessStatusNeedsNoBody(int status)
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(status) };
        using var client = Client(receiver.Address);
        Assert.Equal(new(null), await client.SendAsync(Body, default));

        var request = Assert.Single(receiver.Requests);
        Assert.Equal(("POST", "/v1/traces"), (request.Method, request.Path));
        Assert.Equal("application/x-protobuf", request.Headers["Content-Type"]);
        Assert.Equal("gzip", request.Headers["Content-Encoding"]);
        Assert.NotEqual(Body, request.Sent);
        Assert.Equal(Body, request.Body);
        Assert.Matches(@"^Super-OTLP-Exporter-Dotnet/\d", request.Headers["User-Agent"]);
        Assert.DoesNotContain("Accept-Encoding", request.Headers.Keys);
    }

    [Fact]
    public async Task HeadersAndCompressionFollowTheSettings()
    {
        using var receiver = new Receiver();
        using var client = Client(receiver.Address, ("OTEL_EXPORTER_OTLP_COMPRESSION", "none"),
            ("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=ApiKey%20c3ludGhldGlj==,x-scope=a b,User-Agent=custom"));
        Assert.Null((await client.SendAsync(Body, default)).Error);
        var request = Assert.Single(receiver.Requests);
        Assert.DoesNotContain("Content-Encoding", request.Headers.Keys);
        Assert.Equal(Body, request.Sent);
        Assert.Equal(("ApiKey c3ludGhldGlj==", "a b", "custom"),
            (request.Headers["Authorization"], request.Headers["x-scope"], request.Headers["User-Agent"]));
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task ATemporaryFailureIsRepeatedWithTheSameBody(int status)
    {
        using var receiver = new Receiver { Answer = i => Receiver.Reply(i < 2 ? status : 200, headers: RetrySoon) };
        using var client = Client(receiver.Address);
        Assert.Null((await client.SendAsync(Body, default)).Error);
        Assert.Equal(3, receiver.Requests.Length);
        Assert.All(receiver.Requests, request => Assert.Equal(Body, request.Body));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(413)]
    [InlineData(500)]
    [InlineData(501)]
    public async Task APermanentFailureIsSentOnce(int status)
    {
        using var receiver = new Receiver
        {
            Answer = _ => Receiver.Reply(status, "private detail"u8.ToArray(), RetrySoon + "Location: /elsewhere\r\n")
        };
        using var client = Client(receiver.Address);
        Assert.Equal(new($"returned HTTP {status}", Refused: status == 400), await client.SendAsync(Body, default));
        Assert.Single(receiver.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryAfterDelaysTheNextAttempt(bool date)
    {
        // An HTTP date has whole seconds, so up to one second of it can be lost.
        using var receiver = new Receiver
        {
            Answer = i => Receiver.Reply(i == 0 ? 429 : 200, headers: i > 0 ? "" : date
                ? $"Retry-After: {DateTimeOffset.UtcNow.AddSeconds(3):R}\r\n" : "Retry-After: 2\r\n")
        };
        using var client = Client(receiver.Address);
        Assert.Null((await client.SendAsync(Body, default)).Error);
        var wait = receiver.Requests[1].At - receiver.Requests[0].At;
        Assert.InRange(wait.TotalSeconds, 1.9, 6);
    }

    [Fact]
    public async Task WithoutRetryAfterTheWaitGrowsFromOneSecond()
    {
        using var receiver = new Receiver { Answer = i => Receiver.Reply(i < 2 ? 503 : 200) };
        using var client = Client(receiver.Address);
        Assert.Null((await client.SendAsync(Body, default)).Error);
        var at = receiver.Requests.Select(static request => request.At).ToArray();
        // Half of each wait is random, so that many robots do not repeat in step. It lasts at least
        // 0.5 and then 0.75 seconds, less what a coarse system timer rounds off.
        Assert.InRange((at[1] - at[0]).TotalSeconds, 0.45, 3);
        Assert.InRange((at[2] - at[1]).TotalSeconds, 0.7, 4);
    }

    [Fact]
    public async Task AWaitBeyondTheTimeoutGivesUpAtOnce()
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(503, headers: "Retry-After: 60\r\n") };
        using var client = Client(receiver.Address);
        var time = Stopwatch.StartNew();
        Assert.Equal(new("returned HTTP 503"), await client.SendAsync(Body, default));
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 5);
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task OneTimeoutCoversEveryAttempt()
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Silence };
        using var hanging = Client(receiver.Address, ("OTEL_EXPORTER_OTLP_TIMEOUT", "1200"));
        var time = Stopwatch.StartNew();
        Assert.Equal(new("did not answer in time"), await hanging.SendAsync(Body, default));
        Assert.InRange(time.Elapsed.TotalSeconds, 1.1, 5);
        Assert.Single(receiver.Requests);

        // Windows needs about two seconds to report a closed port.
        using var refused = Client(Receiver.Closed(), ("OTEL_EXPORTER_OTLP_TIMEOUT", "4000"));
        time.Restart();
        Assert.Equal(new("could not be reached"), await refused.SendAsync(Body, default));
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 8);
    }

    [Fact]
    public async Task ALostConnectionIsRepeated()
    {
        // No bytes and a closed connection leave open whether the collector has the data.
        using var receiver = new Receiver { Answer = i => i == 0 ? Receiver.Hangup : Receiver.Reply(200) };
        using var client = Client(receiver.Address);
        Assert.Null((await client.SendAsync(Body, default)).Error);
        Assert.Equal(2, receiver.Requests.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationEndsAnAttemptAndAWait(bool waiting)
    {
        using var stop = new CancellationTokenSource();
        using var receiver = new Receiver
        {
            Answer = _ =>
            {
                stop.CancelAfter(200);
                return waiting ? Receiver.Reply(503, headers: "Retry-After: 9\r\n") : Receiver.Silence;
            }
        };
        using var client = Client(receiver.Address);
        var time = Stopwatch.StartNew();
        Assert.NotNull((await client.SendAsync(Body, stop.Token)).Error);
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 5);
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task APartialSuccessIsCountedAndNeverRepeated()
    {
        var body = EncoderTests.Response(output =>
        {
            output.WriteTag(1, Google.Protobuf.WireFormat.WireType.Varint);
            output.WriteInt64(4);
            output.WriteTag(2, Google.Protobuf.WireFormat.WireType.LengthDelimited);
            output.WriteString("private detail");
        });
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(200, body, RetrySoon) };
        using var client = Client(receiver.Address);
        Assert.Equal(new(null, 4), await client.SendAsync(Body, default));
        Assert.Single(receiver.Requests);
    }

    [Theory]
    // Some backends confirm in another format than protobuf. The first one announces more bytes than it sends.
    [InlineData("Content-Length: 50\r\n", "abc", null)]
    [InlineData("Content-Type: text/plain\r\nContent-Length: 2\r\n", "OK", null)]
    [InlineData("Content-Type: application/json; charset=utf-8\r\nContent-Length: 21\r\n", """{"partialSuccess":{}}""", null)]
    // Another service or a sign-in page behind a wrong address. The type decides, however the page ends.
    [InlineData("Content-Type: text/html; charset=utf-8\r\nContent-Length: 6\r\n", "<html>", "answered with a web page")]
    [InlineData("Content-Type: Text/HTML\r\nContent-Length: 50\r\n", "<html>", "answered with a web page")]
    [InlineData("Content-Type: application/x-protobuf\r\nContent-Length: 6\r\n", "<html>", "sent an invalid answer")]
    // The missing part could have named rejected spans.
    [InlineData("Content-Type: Application/X-Protobuf\r\nContent-Length: 50\r\n", "\n\0", "sent an invalid answer")]
    public async Task OnlyAnAnswerFromAnotherServiceIsAnError(string headers, string body, string? error)
    {
        var answer = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nConnection: close\r\n{headers}\r\n{body}");
        using var receiver = new Receiver { Answer = _ => new(answer) };
        using var client = Client(receiver.Address);
        Assert.Equal(new(error), await client.SendAsync(Body, default));
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task TheRequestTimeoutCoversTheAnswerToo()
    {
        var headers = "HTTP/1.1 200 OK\r\nContent-Type: application/x-protobuf\r\nContent-Length: 50\r\n\r\n";
        using var receiver = new Receiver { Answer = _ => new(System.Text.Encoding.ASCII.GetBytes(headers), Hold: true) };
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", receiver.Address), ("OTEL_EXPORTER_OTLP_TIMEOUT", "20000")])!;
        using var client = new OtlpClient(new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) }, settings);
        var time = Stopwatch.StartNew();
        Assert.Equal(new("sent an invalid answer"), await client.SendAsync(Body, default));
        Assert.InRange(time.Elapsed.TotalSeconds, 0.4, 10);
        // The status confirmed the delivery, so a second request would duplicate the spans.
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task AnAnswerAboveFourMegabytesIsAnError()
    {
        using var receiver = new Receiver { Answer = _ => Receiver.Reply(200, new byte[4 * 1024 * 1024 + 1]) };
        using var client = Client(receiver.Address);
        Assert.Equal(new("sent too long an answer"), await client.SendAsync(Body, default));
        Assert.Single(receiver.Requests);
    }

    [Fact]
    public async Task ExportsCreateNoTraceOfTheirOwn()
    {
        // UiPath and other libraries in the executor can listen to every HTTP request.
        var seen = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name is "" or "System.Net.Http",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity => { lock (seen) seen.Add(activity.Source.Name); },
        };
        ActivitySource.AddActivityListener(listener);
        using var outer = new Activity("Host").Start();
        seen.Clear();

        using var receiver = new Receiver();
        using var client = Client(receiver.Address);
        Assert.Null((await client.SendAsync(Body, default)).Error);
        Assert.Empty(seen);
        Assert.DoesNotContain("traceparent", Assert.Single(receiver.Requests).Headers.Keys);

        // The same listener does see a client with its own handler, so the check above can fail.
        using var other = new HttpClient();
        using var content = new ByteArrayContent(Body) { Headers = { ContentType = new MediaTypeHeaderValue("application/x-protobuf") } };
        using var response = await other.PostAsync(receiver.Address, content);
        Assert.NotEmpty(seen);
        Assert.Contains("traceparent", receiver.Requests[1].Headers.Keys);
    }
}
