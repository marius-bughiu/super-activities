using System.Text.Json;
using Super.Cli.Trace;
using Xunit;

namespace Super.Cli.Tests.Trace;

public sealed class OtlpTraceTests
{
    private static readonly string OwnTrace = TraceData.JobKey.ToString("N");
    private const string CallerTrace = "4bf92f3577b34da6a3ce929d0e0e4736";
    private static string Tempo(object? spans, string status = "COMPLETE") => JsonSerializer.Serialize(new { trace = new { resourceSpans = spans ?? Array.Empty<object>() }, status });
    private static string Jaeger(object spans) => JsonSerializer.Serialize(new { result = new { resourceSpans = spans } });
    private static string[] Args(string view, string backend, TraceServer server, params string[] more) =>
        [view, "--job-key", TraceData.Job, "--backend", backend, "--source", server.Address, .. more];

    [Theory]
    [InlineData("tempo", "/api/v2/traces/")]
    [InlineData("jaeger", "/api/v3/traces/")]
    public async Task ReadsTheTraceOfTheJobByItsKey(string backend, string path)
    {
        using var server = new TraceServer(request => request.Path == path + OwnTrace
            ? backend == "tempo" ? Tempo(TraceData.ResourceSpans()) : Jaeger(TraceData.ResourceSpans()) : null);

        var (code, report) = await TraceData.JsonAsync(Args("failure", backend, server, "--project", TraceData.Project));

        Assert.Equal(1, code);
        Assert.Equal("InvoiceRobot", report.GetProperty("job"u8).GetProperty("process"u8).GetString());
        Assert.Equal(3, report.GetProperty("job"u8).GetProperty("activitiesFound"u8).GetInt32());
        var fault = report.GetProperty("faults"u8)[0];
        Assert.Equal("System.InvalidOperationException", fault.GetProperty("exception"u8).GetString());
        Assert.Equal("The total does not match.", fault.GetProperty("message"u8).GetString());
        Assert.False(fault.GetProperty("handled"u8).GetBoolean());
        Assert.Equal("[redacted]", fault.GetProperty("values"u8).GetProperty("in_ApiPassword"u8).GetString());
        // The telemetry has no IdRef, so a unique name and type is a match and no proof.
        Assert.Equal("matched", fault.GetProperty("location"u8).GetProperty("basis"u8).GetString());
        Assert.Equal("Workflows/Post.xaml", fault.GetProperty("location"u8).GetProperty("file"u8).GetString());
        Assert.Equal("Throw_1", fault.GetProperty("location"u8).GetProperty("idRef"u8).GetString());
        Assert.Equal("GET", Assert.Single(server.Requests).Method);
    }

    [Fact]
    public async Task TempoFindsAJobInTheTraceOfItsCallerAndSendsTheHeaders()
    {
        using var server = new TraceServer(request => request.Path switch
        {
            "/api/search" => $$"""{"traces":[{"traceID":"{{CallerTrace}}"},{"traceID":"../../escape"}]}""",
            "/api/v2/traces/" + CallerTrace => Tempo(TraceData.ResourceSpans(), "PARTIAL"),
            _ => Tempo(null)
        });
        var environment = new Dictionary<string, string> { ["SUPER_TRACE_AUTHORIZATION"] = "Bearer synthetic" };

        var (code, output, _) = await TraceData.RunAsync(Args("get", "tempo", server, "--tenant", "robots"), options => TraceData.Settings(options, environment));

        Assert.Equal(1, code);
        Assert.Contains("Note: The server returned a part of the trace only.", output);
        Assert.Equal(["/api/v2/traces/" + OwnTrace, "/api/search", "/api/v2/traces/" + CallerTrace], server.Requests.Select(request => request.Path));
        Assert.Contains($"{{ resource.{Names.JobKey} = \"{TraceData.Job}\" }}", server.Requests[1].Query);
        Assert.Matches("limit=10&.*start=[0-9]{10}&end=[0-9]{10}$", server.Requests[1].Query);
        Assert.All(server.Requests, request => Assert.Equal(("Bearer synthetic", "robots"), (request.Authorization, request.Tenant)));
    }

    [Fact]
    public async Task JaegerSearchesByAttributeAndTime()
    {
        using var server = new TraceServer(request => request.Path == "/api/v3/traces" ? Jaeger(TraceData.ResourceSpans()) : null);

        var (code, _, _) = await TraceData.RunAsync(Args("get", "jaeger", server, "--service", "InvoiceRobot", "--lookback", "30"));

        Assert.Equal(1, code);
        string query = server.Requests[1].Query;
        Assert.Contains($"query.attributes={{\"{Names.JobKey}\":\"{TraceData.Job}\"}}", query);
        Assert.Contains("query.serviceName=InvoiceRobot", query);
        Assert.Matches("query.startTimeMin=[0-9-]{10}T[0-9:]{8}Z&query.startTimeMax=", query);
    }

    [Theory]
    [InlineData(400)] // Before 2.19, which has other parameter names.
    [InlineData(501)] // A storage that searches only within one service.
    public async Task AJaegerThatCannotSearchIsNoError(int status)
    {
        using var server = new TraceServer(_ => null) { Status = request => request.Path == "/api/v3/traces" ? status : 404 };
        var (code, report) = await TraceData.JsonAsync(Args("failure", "jaeger", server));
        Assert.Equal(3, code);
        Assert.False(report.GetProperty("complete"u8).GetBoolean());
        string notes = report.GetProperty("notes"u8).GetRawText();
        Assert.Contains("needs Jaeger 2.19 or later", notes);
        Assert.Contains("--service", notes);
        Assert.Contains("Nothing was found", notes);
    }

    [Theory]
    // The caller can have handled the failure of the shorter run.
    [InlineData("Closed", "Faulted", "Unknown", 3, "ended differently: Closed, Faulted")]
    [InlineData("Faulted", "Closed", "Unknown", 3, "ended differently: Closed, Faulted")]
    [InlineData("Faulted", "Terminated", "Faulted", 1, null)]
    [InlineData("Closed", "Closed", "Closed", 0, null)]
    public async Task RunsWithoutAKnownCallerMustAgreeOnTheOutcome(string first, string second, string outcome, int expected, string? note)
    {
        using var server = new TraceServer(_ => Tempo(TraceData.Resource(TraceData.JobSpan("a1", "one", 0, 1000, first), TraceData.JobSpan("a2", "two", 50, 300, second))));
        var (code, report) = await TraceData.JsonAsync(Args("get", "tempo", server));
        Assert.Equal((expected, outcome), (code, report.GetProperty("job"u8).GetProperty("outcome"u8).GetString()));
        // Without a known outcome the field is not there. False would say that nothing failed.
        Assert.Equal(expected != 3, report.GetProperty("job"u8).TryGetProperty("failed"u8, out _));
        Assert.Equal(note != null, report.GetProperty("notes"u8).GetRawText().Contains(note ?? "ended differently"));
    }

    [Fact]
    public async Task AFailedRunBelowAnotherOneIsNotTheOutcome()
    {
        using var server = new TraceServer(_ => Tempo(TraceData.Resource(TraceData.JobSpan("a1", "one", 0, 1000, "Closed"), TraceData.JobSpan("a2", "two", 50, 300, "Faulted", "a1"))));
        var (code, output, _) = await TraceData.RunAsync(Args("get", "tempo", server));
        Assert.Equal(0, code);
        Assert.Contains("Closed", output);
    }

    [Theory]
    [InlineData(null, "Unfinished", 3)]
    [InlineData("Closed", "Closed", 0)]
    [InlineData("Faulted", "Faulted", 1)]
    public async Task APausedJobHasTheOutcomeOfItsLastPart(string? last, string outcome, int expected)
    {
        using var server = new TraceServer(_ => Tempo(TraceData.Resource(TraceData.JobSpan("a1", "one", 0, 1000, null), TraceData.JobSpan("a2", "one", 9000, 300, last))));
        var (code, report) = await TraceData.JsonAsync(Args("get", "tempo", server));
        Assert.Equal((expected, outcome), (code, report.GetProperty("job"u8).GetProperty("outcome"u8).GetString()));
        Assert.Equal(last == null, report.GetProperty("notes"u8).GetRawText().Contains("has no end"));
    }

    [Fact]
    public async Task JsonSurvivesAConsoleWithAnotherEncoding()
    {
        const string name = "Pr\u00fcfe Rechnung \u8acb\u6c42 \U0001F600";
        using var server = new TraceServer(_ => Tempo(TraceData.Resource(TraceData.JobSpan("a1", "one", 0, 1000, "Closed"), TraceData.Span("a2", "a1", name, 0, 10, false, null))));
        var (_, output, _) = await TraceData.RunAsync([.. Args("get", "tempo", server), "--json"]);
        Assert.All(output, c => Assert.InRange(c, '\0', '~'));
        using var report = JsonDocument.Parse(output);
        Assert.Equal(name, report.RootElement.GetProperty("activities"u8)[0].GetProperty("name"u8).GetString());
    }

    [Fact]
    public async Task SpansOfOtherJobsAreNotShown()
    {
        using var server = new TraceServer(_ => Tempo(TraceData.ResourceSpans("99999999-dc95-4196-9094-f0dca4d57a4e")));
        var (code, output, _) = await TraceData.RunAsync(Args("get", "tempo", server));
        Assert.Equal(3, code);
        Assert.DoesNotContain("invoice", output);
    }

    [Fact]
    public async Task WithoutFaultRecordsTheInnermostFailedActivityIsShown()
    {
        using var server = new TraceServer(_ => Jaeger(TraceData.ResourceSpans(faults: false)));
        var (code, report) = await TraceData.JsonAsync(Args("failure", "jaeger", server));
        Assert.Equal(1, code);
        var fault = report.GetProperty("faults"u8).EnumerateArray().Single();
        Assert.Equal("Check invoice total", fault.GetProperty("activity"u8).GetString());
        Assert.False(fault.TryGetProperty("exception"u8, out _));
        Assert.Contains(report.GetProperty("notes"u8).EnumerateArray(), note => note.GetString()!.Contains("Select Activity faults"));
    }

    [Fact]
    public async Task SlowestUsesTheTimeWithoutChildren()
    {
        using var server = new TraceServer(_ => Tempo(TraceData.ResourceSpans()));
        var (_, report) = await TraceData.JsonAsync(Args("slowest", "tempo", server, "--top", "2"));
        var list = report.GetProperty("activities"u8).EnumerateArray().ToArray();
        Assert.Equal(["Check invoice total", "Delay"], list.Select(item => item.GetProperty("name"u8).GetString()));
        Assert.Equal(3480, list[0].GetProperty("ownMs"u8).GetDouble());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"trace":{"resourceSpans":[1,{"resource":{"attributes":[{"key":5}]}}]}}""")]
    public async Task UnexpectedAnswersAreNoSuccess(string body)
    {
        using var server = new TraceServer(_ => body);
        var (code, _, _) = await TraceData.RunAsync(Args("get", "tempo", server));
        Assert.True(code is 2 or 3);
    }
}
