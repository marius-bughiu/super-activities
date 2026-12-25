using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Super.Governance.Activities;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>The activities with the AI budget of M.Super.Governance.Activities in the same project.</summary>
public sealed class AiBudgetTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";
    private static readonly string[] Requests = ["tools/list", "tools/call", "resources/list", "resources/read", "prompts/get"];

    // Each run needs a counter of its own.
    private static AiUsageExtension Counter(string? budget)
    {
        using var scope = new RuntimeScope(null, new RunConfiguration(new Job.Settings(
            budget == null ? [] : new() { [GovernanceSettingKeys.AiBudget] = budget })));
        return new();
    }

    private static CallMcpTool Echo(OutArgument<string>? text = null) =>
        new() { Tool = "echo", ArgumentsJson = """{"message":"a"}""", Text = text };

    private static string?[] Outcomes(Job job) => [.. job.Records.Where(record => Job.Field(record, SecurityRecord.Name) == "ai.call")
        .Select(record => Job.Field(record, Ai + "outcome"))];

    [Fact]
    public async Task AUsedUpBudgetStopsTheNextCallBeforeItIsSent()
    {
        using var server = Server.Stdio();
        var job = new Job(server.Scope(Echo(), Echo(), Echo()), server.Allow("echo"), observer: Counter("""{"job":{"calls":2}}"""));
        var error = await job.Fails<AiBudgetExceededException>();

        Assert.Equal(("job.calls", 2m, 2m), (error.Budget, error.Limit, error.Used));
        Assert.Equal(2, server.Methods.Count(method => method == "tools/call"));
        Assert.Equal(["completed", "completed", "blocked"], Outcomes(job));
        var refused = job.Records.Last(record => Job.Field(record, Ai + "outcome") != null);
        Assert.Equal((typeof(AiBudgetExceededException).FullName, "echo"), (Job.Field(refused, Ai + "error_type"), Job.Field(refused, "gen_ai.tool.name")));
        var budget = Assert.Single(job.Records, record => Job.Field(record, SecurityRecord.Name) == "ai.budget");
        Assert.Equal(("job.calls", "refused"), (Job.Field(budget, Ai + "budget_name"), Job.Field(budget, Ai + "budget_action")));
        Assert.Contains(job.Log, line => line.Contains("SUPER-D032"));
    }

    [Theory, InlineData("""{"job":{"calls":0}}""", "job.calls"), InlineData("{", "configuration")]
    public async Task EveryActivityAsksForTheBudget(string budget, string name)
    {
        Activity[] activities = [new ListMcpTools(), Echo(), new ListMcpResources(), new ReadMcpResource { Uri = "test://greeting" }, new GetMcpPrompt { Prompt = "greet" }];
        foreach (var activity in activities)
        {
            using var server = Server.Stdio();
            var job = new Job(server.Scope(activity), server.Allow("echo"), observer: Counter(budget));
            Assert.Equal(name, (await job.Fails<AiBudgetExceededException>()).Budget);
            Assert.Empty(server.Methods.Intersect(Requests));
            Assert.Equal(["blocked"], Outcomes(job));
        }
    }

    [Fact]
    public async Task AWorkflowCanGoOnWithoutTheTool()
    {
        using var server = Server.Stdio();
        var text = new Slot<string>();
        var job = new Job(server.Scope(new TryCatch
        {
            Try = Echo(),
            Catches = { new Catch<AiBudgetExceededException> { Action = new ActivityAction<AiBudgetExceededException> { Handler = Step(() => text.Value = "without") } } }
        }), server.Allow("echo"), observer: Counter("""{"job":{"calls":0}}"""));
        await job.Succeeds();
        Assert.Equal("without", text.Value);
    }

    [Fact]
    public async Task EachCallCountsOnceWhateverItsResult()
    {
        using var server = Server.Stdio();
        var json = new Slot<string>();
        var late = new CallMcpTool { Tool = "wait", ArgumentsJson = """{"milliseconds":30000}""" };
        var scope = server.Scope(new ListMcpTools(), Echo(), new CallMcpTool { Tool = "fail", ArgumentsJson = """{"reason":"No such order"}""" },
            // The allow-list stops this one, so it is no call.
            Ignore<McpNotAllowedException>(new CallMcpTool { Tool = "add" }), Ignore<McpTimeoutException>(late), new GetAiUsageSummary { Json = json.Out });
        scope.RequestTimeout = TimeSpan.FromSeconds(5);
        var job = new Job(scope, server.Allow("echo", "fail", "wait"), observer: Counter(null));
        await job.Succeeds();

        Assert.Equal(["completed", "completed", "failed", "blocked", "canceled"], Outcomes(job));
        var usage = JsonDocument.Parse(json.Value).RootElement.GetProperty("ai");
        Assert.Equal(4, usage.GetProperty("calls").GetInt32());
        Assert.Equal([("Super.Mcp.Activities.CallMcpTool", "tool", 3), ("Super.Mcp.Activities.ListMcpTools", "tool", 1)], usage.GetProperty("groups").EnumerateArray()
            .Select(group => (group.GetProperty("name").GetString()!, group.GetProperty("kind").GetString()!, group.GetProperty("calls").GetInt32())));
    }

    private static TryCatch Ignore<T>(Activity step) where T : Exception => new() { Try = step, Catches = { new Catch<T>() } };
}
