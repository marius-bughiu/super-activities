using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Super.Cli.Trace;
using Xunit;

namespace Super.Cli.Tests.Trace;

public sealed class AzureTraceTests
{
    private const string Resource = "11111111-2222-4333-8444-555555555555";
    private static readonly string[] Columns = ["part", "at", "id", "parent", "name", "version", "type", "message", "failed", "ms", "bag"];

    // The documented example of the API returns numbers and Booleans as text. Accept both.
    private static string Answer(IEnumerable<object[]> rows, bool partial = false) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["tables"] = new[] { new { name = "PrimaryResult", columns = Columns.Select(name => new { name, type = "string" }), rows } },
        [partial ? "error" : "other"] = new { code = "PartialError" }
    });

    private static string Bag(params (string, string)[] items) => JsonSerializer.Serialize(items.ToDictionary(item => item.Item1, item => item.Item2));

    private static object[][] Job() =>
    [
        ["job", "2026-12-01T08:30:00Z", "a1", "", "InvoiceRobot", "1.4.0", "", "", "True", "5520", Bag((Names.JobKey, TraceData.Job), (Names.WorkflowFile, "Main.xaml"), (Names.RunOutcome, "Faulted"))],
        ["fault", "2026-12-01T08:30:05.5Z", "", "a2", "", "", "System.InvalidOperationException", "The message was not captured.", true, 0,
            Bag((Names.ActivityName, "Check invoice total"), (Names.ActivityClrType, TraceData.Throw), (Names.WorkflowFile, "Main.xaml"), (Names.FaultHandled, "false"), (Names.FaultKind, "Unhandled"))],
        ["activity", "2026-12-01T08:30:02Z", "a2", "a1", "Check invoice total", "", "", "", "true", 3480.5, Bag((Names.ActivityClrType, TraceData.Throw), (Names.ActivityState, "Faulted"))]
    ];

    private sealed class Service(HttpStatusCode status, string body) : HttpMessageHandler
    {
        internal List<(HttpMethod Method, string Address, string? Token, string Body)> Requests { get; } = [];
        internal string[] Scopes { get; private set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), await request.Content!.ReadAsStringAsync(token)));
            return new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        internal TraceSettings Settings(CommandOptions options) => new(options, _ => null, () => new HttpClient(this, disposeHandler: false),
            _ => DelegatedTokenCredential.Create((context, _) =>
            {
                Scopes = context.Scopes;
                return new("synthetic-token", DateTimeOffset.MaxValue);
            }));
    }

    private static string[] Args(string backend, params string[] more) => ["failure", "--job-key", TraceData.Job, "--backend", backend, "--source", Resource, .. more];

    [Theory]
    [InlineData("appinsights", "https://api.applicationinsights.io/", "https://api.applicationinsights.io/.default", "v1/apps/", "customDimensions")]
    [InlineData("loganalytics", "https://api.loganalytics.azure.com/", "https://api.loganalytics.io/.default", "v1/workspaces/", "Properties")]
    public async Task QueriesOneResourceWithATokenOfEntraId(string backend, string service, string scope, string path, string bag)
    {
        var azure = new Service(HttpStatusCode.OK, Answer(Job()));

        var (code, report) = await TraceData.JsonAsync(Args(backend, "--lookback", "14"), azure.Settings);

        Assert.Equal(1, code);
        var (method, address, token, body) = Assert.Single(azure.Requests);
        Assert.Equal((HttpMethod.Post, service + path + Resource + "/query", "Bearer synthetic-token"), (method, address, token));
        Assert.Equal([scope], azure.Scopes);
        using var request = JsonDocument.Parse(body);
        Assert.Equal("P14D", request.RootElement.GetProperty("timespan"u8).GetString());
        string query = request.RootElement.GetProperty("query"u8).GetString()!;
        Assert.Contains($"let job = \"{TraceData.Job}\";", query);
        Assert.Contains(bag + " has job", query);
        // Kusto rejects its reserved words as plain column names.
        Assert.DoesNotMatch(@"[\s,(](kind|time|table|by|on|in)\s*(=|,)", query);
        Assert.Contains($"| take {AzureLogs.MaxRecords + 1}", query);

        var fault = report.GetProperty("faults"u8)[0];
        Assert.Equal("System.InvalidOperationException", fault.GetProperty("exception"u8).GetString());
        Assert.False(fault.TryGetProperty("message"u8, out _));
        Assert.Equal("Check invoice total", fault.GetProperty("path"u8)[0].GetString());
        Assert.Equal("1.4.0", report.GetProperty("job"u8).GetProperty("version"u8).GetString());
    }

    [Fact]
    public async Task TheLengthOfAShortenedArgumentIsNoArgument()
    {
        object[] fault = ["fault", "2026-12-01T08:30:05.5Z", "", "a2", "", "", "System.InvalidOperationException", "", true, 0,
            Bag((Names.ActivityName, "Post"), (Names.Argument + "in_Body", "abc...[truncated, 10000 chars]"), (Names.Argument + "in_Body.length", "10000"))];
        var azure = new Service(HttpStatusCode.OK, Answer([Job()[0], fault]));

        var (_, report) = await TraceData.JsonAsync(Args("appinsights"), azure.Settings);

        var value = Assert.Single(report.GetProperty("faults"u8)[0].GetProperty("values"u8).EnumerateObject());
        Assert.Equal(("in_Body", "abc...[truncated, 10000 chars]"), (value.Name, value.Value.GetString()));
    }

    [Fact]
    public async Task ALimitedOrPartialAnswerIsNotComplete()
    {
        object[] row = ["activity", "2026-12-01T08:30:02Z", "", "a1", "Step", "", "", "", "false", 1, "{}"];
        var rows = Enumerable.Range(0, AzureLogs.MaxRecords + 1).Select(index => { var copy = (object[])row.Clone(); copy[2] = $"s{index}"; return copy; });
        var trace = AzureLogs.Read(Encoding.UTF8.GetBytes(Answer(rows)), "host");
        Assert.False(trace.Complete);
        Assert.Equal(AzureLogs.MaxRecords, trace.Spans.Count);

        var azure = new Service(HttpStatusCode.OK, Answer([], partial: true));
        var (code, output, _) = await TraceData.RunAsync(Args("appinsights"), azure.Settings);
        Assert.Equal(3, code);
        Assert.Contains("a part of the records", output);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, 3, "")]
    [InlineData(HttpStatusCode.Forbidden, 2, "a role that can read this resource")]
    [InlineData(HttpStatusCode.NotFound, 2, "Check --source")]
    [InlineData(HttpStatusCode.OK, 2, "unknown format")]
    public async Task ExplainsOtherAnswers(HttpStatusCode status, int expected, string message)
    {
        var azure = new Service(status, status == HttpStatusCode.NoContent ? "" : """{"error":{"message":"private-sentinel"}}""");
        var (code, _, error) = await TraceData.RunAsync(Args("appinsights"), azure.Settings);
        Assert.Equal(expected, code);
        Assert.Contains(message, error);
        Assert.DoesNotContain("private-sentinel", error);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("dev", true)]
    [InlineData("prod", true)]
    [InlineData(" EnvironmentCredential ", true)]
    [InlineData("WorkloadIdentityCredential", true)]
    [InlineData("managedidentitycredential", true)]
    [InlineData("AzureCliCredential", true)]
    [InlineData("InteractiveBrowserCredential", false)]
    [InlineData("VisualStudioCredential", false)]
    [InlineData("VisualStudioCodeCredential", false)]
    [InlineData("AzurePowerShellCredential", false)]
    [InlineData("AzureDeveloperCliCredential", false)]
    [InlineData("AzurePipelinesCredential", false)]
    [InlineData("BrokerCredential", false)]
    [InlineData("ManagedIdentityAsFederatedIdentityCredential", false)]
    [InlineData(" ", false)]
    public async Task OnlyFourKindsOfSignInAreUsed(string? selection, bool allowed)
    {
        // Azure.Identity reads the variable of the process itself, so test the real one.
        const string variable = "AZURE_TOKEN_CREDENTIALS";
        string? before = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, selection);
        try
        {
            string[] sources = [];
            var azure = new Service(HttpStatusCode.NoContent, "");
            var (code, _, error) = await TraceData.RunAsync(Args("appinsights"), options => new(options, Environment.GetEnvironmentVariable,
                () => new HttpClient(azure, disposeHandler: false), client =>
                {
                    sources = Sources(AzureLogs.SignIn(client));
                    return DelegatedTokenCredential.Create((_, _) => new("synthetic-token", DateTimeOffset.MaxValue));
                }));
            Assert.Equal(allowed ? 3 : 2, code);
            Assert.Equal(allowed, sources.Length > 0);
            Assert.All(sources, name => Assert.Contains(name, new[] { "EnvironmentCredential", "WorkloadIdentityCredential", "ManagedIdentityCredential", "AzureCliCredential" }));
            if (selection == null) Assert.Equal(["EnvironmentCredential", "WorkloadIdentityCredential", "ManagedIdentityCredential", "AzureCliCredential"], sources);
            if (!allowed) Assert.Contains(variable, error);
        }
        finally { Environment.SetEnvironmentVariable(variable, before); }
    }

    // The library does not show its chain. If an update renames the field, check the chain again.
    private static string[] Sources(TokenCredential credential) => ((TokenCredential[])typeof(DefaultAzureCredential)
        .GetField("_sources", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(credential)!).Select(source => source.GetType().Name).ToArray();

    [Fact]
    public async Task AFailedSignInNamesNoAccount()
    {
        var (code, _, error) = await TraceData.RunAsync(Args("appinsights"), options => new(options, _ => null, () => new HttpClient(),
            _ => DelegatedTokenCredential.Create((_, _) => throw new AuthenticationFailedException("private-sentinel"))));
        Assert.Equal(2, code);
        Assert.Contains("az login", error);
        Assert.DoesNotContain("private-sentinel", error);
    }

    [Theory]
    [InlineData("--api-key", "synthetic-key", "", "", Resource)]
    [InlineData("", "", "SUPER_TRACE_API_KEY", "synthetic-key", Resource)]
    [InlineData("", "", "SUPER_TRACE_AUTHORIZATION", "x-api-key synthetic-key", Resource)]
    [InlineData("", "", "", "", "InstrumentationKey=synthetic-key")]
    public async Task ApiKeysAreRejected(string option, string value, string variable, string setting, string source)
    {
        string[] args = ["get", "--job-key", TraceData.Job, "--backend", "appinsights", "--source", source];
        if (option != "") args = [.. args, option, value];
        var (code, _, error) = await TraceData.RunAsync(args, options => TraceData.Settings(options, new Dictionary<string, string> { [variable] = setting }));
        Assert.Equal(2, code);
        Assert.Contains("Microsoft Entra ID only", error);
        Assert.Contains("API keys", error);
        Assert.DoesNotContain("synthetic-key", error);
    }
}
