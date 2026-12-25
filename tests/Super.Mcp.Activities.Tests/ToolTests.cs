using System.Activities;
using System.Text.Json;
using Super.Extensions;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>Whole workflows against a server that is built with the official SDK.</summary>
public sealed class ToolTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";

    // Every revision over every transport. Without a version the server speaks the old and the new protocol.
    public static TheoryData<bool, string?, string> Servers => new()
    {
        { false, null, Server.Modern }, { false, Server.Modern, Server.Modern }, { false, Server.Legacy, Server.Legacy }, { false, Server.Older, Server.Older },
        { true, null, Server.Modern }, { true, Server.Modern, Server.Modern }, { true, Server.Legacy, Server.Legacy }, { true, Server.Older, Server.Older },
    };

    [Theory, MemberData(nameof(Servers))]
    public async Task AWorkflowUsesToolsResourcesAndPrompts(bool http, string? version, string expected)
    {
        using var server = http ? Server.Http(version) : Server.Stdio(version);
        var (tools, text, structured, failed) = (new Slot<McpTool[]>(), new Slot<string>(), new Slot<string>(), new Slot<bool>());
        var (resources, greeting, bytes, prompt, messages) = (new Slot<McpResource[]>(), new Slot<string>(), new Slot<McpResourceContent[]>(),
            new Slot<string>(), new Slot<McpPromptMessage[]>());
        var job = new Job(server.Scope(
            new ListMcpTools { Tools = tools.Out },
            new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"Grüße"}""", Text = text.Out, IsError = failed.Out },
            new CallMcpTool { Tool = "add", Arguments = In(new Dictionary<string, object> { ["a"] = 2, ["b"] = 3L }), StructuredContent = structured.Out },
            new ListMcpResources { Resources = resources.Out },
            new ReadMcpResource { Uri = "test://greeting", Text = greeting.Out },
            new ReadMcpResource { Uri = "test://bytes", Contents = bytes.Out },
            new GetMcpPrompt { Prompt = "greet", Arguments = In(new Dictionary<string, string> { ["name"] = "Ada" }), Text = prompt.Out, Messages = messages.Out }),
            server.Allow("echo", "add"));
        await job.Succeeds();

        Assert.Contains(job.Log, line => line.EndsWith($"with the protocol revision {expected}."));
        Assert.Equal(["add", "echo"], tools.Value.Where(tool => tool.IsAllowed).Select(tool => tool.Name).Order());
        var echo = tools.Value.Single(tool => tool.Name == "echo");
        Assert.Equal("Returns the message.", echo.Description);
        Assert.Contains("message", echo.InputSchema);
        Assert.False(tools.Value.Single(tool => tool.Name == "fail").IsAllowed);
        Assert.Equal(("Echo: Grüße", false), (text.Value, failed.Value));
        Assert.Equal(5, JsonDocument.Parse(structured.Value).RootElement.GetProperty("total").GetInt32());
        Assert.Equal(["test://bytes", "test://greeting"], resources.Value.Select(item => item.Uri).Order());
        Assert.Equal("Hello", greeting.Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(bytes.Value).Data);
        Assert.Equal("Say hello to Ada.", prompt.Value);
        Assert.Equal("user", Assert.Single(messages.Value).Role);

        Assert.Equal(["tools/list", "tools/call", "tools/call", "resources/list", "resources/read", "resources/read", "prompts/get"],
            job.Records.Select(record => Job.Field(record, "mcp.method.name")));
        Assert.Equal(expected == Server.Modern, !server.Methods.Contains("initialize"));
    }

    // Somebody who kept the texts of the workflow must be able to check a record. Each hash covers one of these forms.
    [Fact]
    public async Task HashesCoverTheTextsOfTheWorkflow()
    {
        const string json = "{ \"message\": \"Grüße + <b> & 'c'\" }";
        using var server = Server.Stdio();
        var (content, sum, structured, greeting, bytes, prompt) = (new Slot<string>(), new Slot<string>(), new Slot<string>(), new Slot<string>(),
            new Slot<McpResourceContent[]>(), new Slot<string>());
        var job = new Job(server.Scope(
            new CallMcpTool { Tool = "echo", ArgumentsJson = json, Content = content.Out },
            new CallMcpTool { Tool = "echo", Arguments = In(new Dictionary<string, object> { ["message"] = "Grüße + 'c'" }) },
            new CallMcpTool { Tool = "add", Arguments = In(new Dictionary<string, object> { ["a"] = 2, ["b"] = 3 }), Content = sum.Out, StructuredContent = structured.Out },
            new ReadMcpResource { Uri = "test://greeting", Text = greeting.Out },
            new ReadMcpResource { Uri = "test://bytes", Contents = bytes.Out },
            new GetMcpPrompt { Prompt = "greet", Arguments = In(new Dictionary<string, string> { ["name"] = "Jürgen" }), Text = prompt.Out },
            new CallMcpTool { Tool = "environment" }),
            server.Allow("echo", "add", "environment"));
        await job.Succeeds();
        string[] Hashes(int record) => [Job.Field(job.Records[record], Ai + "input_hash")!, Job.Field(job.Records[record], Ai + "output_hash")!];
        Assert.Equal([Job.Hash(json), Job.Hash(content.Value)], Hashes(0));
        Assert.Equal(Job.Hash("""{"message":"Grüße + 'c'"}"""), Hashes(1)[0]);
        Assert.Equal([Job.Hash("""{"a":2,"b":3}"""), Job.Hash(sum.Value + "\n" + structured.Value)], Hashes(2));
        Assert.Equal([Job.Hash("test://greeting"), Job.Hash(greeting.Value)], Hashes(3));
        Assert.Equal(Job.Hash(Convert.ToBase64String(bytes.Value[0].Data!)), Hashes(4)[1]);
        Assert.Equal([Job.Hash("""{"name":"greet","arguments":{"name":"Jürgen"}}"""), Job.Hash(prompt.Value)], Hashes(5));
        Assert.Equal(Job.Hash("{}"), Hashes(6)[0]);
    }

    [Fact]
    public async Task AWrongInputIsAnMcpException()
    {
        using var server = Server.Stdio();
        async Task<string> Message(McpClientScope scope) => (await new Job(scope, server.Allow("echo")).Fails<McpException>()).Message;
        Assert.Contains("JSON", await Message(server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = "{" })));
        Assert.Contains("name of a tool", await Message(server.Scope(new CallMcpTool { Tool = " " })));
        Assert.Contains("name of a prompt", await Message(server.Scope(new GetMcpPrompt { Prompt = " " })));
        Assert.Contains("address of a resource", await Message(server.Scope(new ReadMcpResource { Uri = " " })));
        var scope = server.Scope(new ListMcpTools());
        scope.ConnectTimeout = TimeSpan.Zero;
        Assert.StartsWith("Connect timeout", await Message(scope));
        scope = server.Scope(new ListMcpTools());
        scope.RequestTimeout = TimeSpan.FromDays(2);
        Assert.StartsWith("Request timeout", await Message(scope));
        scope = server.Scope(new ListMcpTools());
        scope.EnvironmentVariables = In(new Dictionary<string, string> { ["A=B"] = "a" });
        await new Job(scope, JsonSerializer.Serialize(new { servers = new[] { new { command = "dotnet", arguments = server.Arguments, variables = new[] { "A=B" } } } }))
            .Fails<McpException>();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task EachCallWritesOneRecordWithAHashAndSendsTheTrace(bool http)
    {
        const string arguments = """{"message":"Order 7731 of Dana Example"}""";
        using var server = http ? Server.Http() : Server.Stdio();
        var run = new Slot<string>();
        var job = new Job(server.Scope(new GetTraceContext { TraceParent = run.Out }, new CallMcpTool { DisplayName = "Ask", Tool = "echo", ArgumentsJson = arguments }), server.Allow("echo"));
        await job.Succeeds();

        var record = Assert.Single(job.Records);
        Assert.Equal(("execute_tool", "echo", "tools/call", "completed"), (Job.Field(record, "gen_ai.operation.name"),
            Job.Field(record, "gen_ai.tool.name"), Job.Field(record, "mcp.method.name"), Job.Field(record, Ai + "outcome")));
        Assert.Equal((http ? "127.0.0.1" : "dotnet", Job.Hash(arguments)), (Job.Field(record, Ai + "server"), Job.Field(record, Ai + "input_hash")));
        Assert.NotNull(Job.Field(record, Ai + "output_hash"));
        Assert.True(double.Parse(Job.Field(record, Ai + "duration_ms")!, System.Globalization.CultureInfo.InvariantCulture) > 0);
        foreach (var text in job.Log.Append(record.GetRawText())) Assert.DoesNotContain("Dana", text);
        var trace = server.Sent("tools/call").GetProperty("_meta").GetProperty("traceparent").GetString();
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-0[0-3]$", trace);
        Assert.Equal(run.Value[..36], trace![..36]);
    }

    [Fact]
    public async Task AToolThatReportsAnErrorDoesNotEndTheWorkflow()
    {
        using var server = Server.Stdio();
        var (text, failed) = (new Slot<string>(), new Slot<bool>());
        var job = new Job(server.Scope(new CallMcpTool
        {
            Tool = "fail", ArgumentsJson = """{"reason":"No such order"}""", Text = text.Out, IsError = failed.Out
        }), server.Allow("fail"));
        await job.Succeeds();
        Assert.Equal(("No such order", true), (text.Value, failed.Value));
        var record = Assert.Single(job.Records);
        Assert.Equal(("failed", "tool_error"), (Job.Field(record, Ai + "outcome"), Job.Field(record, Ai + "error_type")));
    }

    [Fact]
    public async Task TextComesFromTextBlocksAndContentKeepsTheRest()
    {
        using var server = Server.Stdio();
        var (text, content, structured) = (new Slot<string>(), new Slot<string>(), new Slot<string> { Value = "old" });
        await new Job(server.Scope(new CallMcpTool { Tool = "picture", Text = text.Out, Content = content.Out, StructuredContent = structured.Out }),
            server.Allow("pic*")).Succeeds();
        Assert.Equal("One pixel\nA note", text.Value);
        Assert.Equal(["text", "image", "resource"], JsonDocument.Parse(content.Value).RootElement.EnumerateArray().Select(block => block.GetProperty("type").GetString()));
        Assert.Null(structured.Value);
    }

    [Fact]
    public async Task AnErrorOfTheProtocolHasItsCodeButNoTextOfTheServerInTheMessage()
    {
        using var server = Server.Stdio();
        var job = new Job(server.Scope(new ReadMcpResource { Uri = "test://customer-4711" }), server.Allow());
        var error = await job.Fails<McpRequestException>();
        Assert.Equal(-32602, error.Code);
        Assert.Contains("customer-4711", error.ServerMessage);
        Assert.DoesNotContain("customer-4711", error.ToString());
        Assert.Equal(("failed", "-32602"), (Job.Field(Assert.Single(job.Records), Ai + "outcome"), Job.Field(job.Records[0], Ai + "error_type")));
        Assert.All(job.Log, line => Assert.DoesNotContain("customer-4711", line));
    }

    [Theory, InlineData(null), InlineData(Server.Legacy)]
    public async Task ATimeoutTellsTheServerAndIsRecorded(string? version)
    {
        using var server = Server.Stdio(version);
        var scope = server.Scope(new CallMcpTool { Tool = "wait", ArgumentsJson = """{"milliseconds":30000}""" });
        scope.RequestTimeout = TimeSpan.FromMilliseconds(500);
        var job = new Job(scope, server.Allow("wait"));
        Assert.Contains("within 0.5 s", (await job.Fails<McpTimeoutException>()).Message);
        Assert.Contains("notifications/cancelled", server.Methods);
        Assert.Equal(("canceled", typeof(McpTimeoutException).FullName), (Job.Field(Assert.Single(job.Records), Ai + "outcome"),
            Job.Field(job.Records[0], Ai + "error_type")));
    }

    [Fact]
    public async Task BranchesShareOneServer()
    {
        using var server = Server.Stdio();
        var texts = Enumerable.Range(0, 8).Select(_ => new Slot<string>()).ToArray();
        var branches = new System.Activities.Statements.Parallel();
        for (int i = 0; i < texts.Length; i++)
            branches.Branches.Add(new CallMcpTool { Tool = "echo", ArgumentsJson = $"{{\"message\":\"{i}\"}}", Text = texts[i].Out });
        var job = new Job(server.Scope(branches), server.Allow("echo"));
        await job.Succeeds();
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"Echo: {i}"), texts.Select(text => text.Value));
        Assert.Equal(8, job.Records.Length);
    }

    [Fact]
    public async Task WithoutSuperInitializeACallWorksAndHasNoRecord()
    {
        using var server = Server.Stdio();
        var text = new Slot<string>();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"a"}""", Text = text.Out }),
            server.Allow("echo"), initialize: false);
        await job.Succeeds();
        Assert.Equal("Echo: a", text.Value);
        Assert.Contains(job.Log, line => line.Contains("Run Super Initialize first"));
        Assert.False(server.Sent("tools/call").GetProperty("_meta").TryGetProperty("traceparent", out _));
    }

    [Fact]
    public async Task AnActivityOutsideOfAScopeSaysWhatIsMissing() =>
        Assert.Contains("MCP Client Scope", (await new Job(new ListMcpTools(), allowed: null).Fails<McpException>()).Message);
}
