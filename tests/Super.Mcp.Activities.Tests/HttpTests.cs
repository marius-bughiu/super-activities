using System.Activities;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>Streamable HTTP: credentials, headers and servers that do not follow the rules.</summary>
public sealed class HttpTests : IDisposable
{
    private const string Setting = "SUPER_EXTENSIONS_OUTBOUND_HTTP";
    private const string Discovered = """{"jsonrpc":"2.0","id":1,"result":{"resultType":"complete","supportedVersions":["2026-07-28"],"capabilities":{}}}""";
    private const string Token = """{"access_token":"synthetic-access","token_type":"Bearer","expires_in":3600}""";

    public void Dispose() => Environment.SetEnvironmentVariable(Setting, null);

    private static string Answer(long id, string result) => $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{result}}}";
    private static string Text(long id, string text) => Answer(id, $"{{\"resultType\":\"complete\",\"content\":[{{\"type\":\"text\",\"text\":\"{text}\"}}]}}");

    /// <summary>A scope with one call against an HTTPS server that only this test trusts.</summary>
    private static (McpClientScope Scope, string Allowed, Slot<string> Text) Call(OutboundTestServer server, string tool = "echo")
    {
        Environment.SetEnvironmentVariable(Setting, JsonSerializer.Serialize(
            new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = 10000 }));
        var text = new Slot<string>();
        var scope = new McpClientScope
        {
            Transport = McpServerTransport.StreamableHttp, Url = server.Endpoint.AbsoluteUri,
            Body = new() { Handler = new CallMcpTool { Tool = tool, ArgumentsJson = """{"region":"Köln","count":3}""", Text = text.Out } }
        };
        return (scope, JsonSerializer.Serialize(new { servers = new[] { new { url = server.Endpoint.AbsoluteUri, tools = new[] { "*" } } } }), text);
    }

    private static string? Header((string[] Headers, string Body) request, string name) =>
        request.Headers.FirstOrDefault(line => line.StartsWith(name + ": ", StringComparison.OrdinalIgnoreCase))?[(name.Length + 2)..];

    [Fact]
    public async Task HeadersReachTheServer()
    {
        using var server = Server.Http(null, "--key", "synthetic-key");
        var (job, scope) = (default(Job), server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"a"}""" }));
        scope.Headers = In(new Dictionary<string, string> { ["X-Tenant"] = "7" });
        scope.SecretHeaders = In(new Dictionary<string, System.Security.SecureString> { ["X-Api-Key"] = Job.Secret("synthetic-key") });
        await (job = new Job(scope, server.Allow("echo"))).Succeeds();
        var headers = server.Received.Last(item => item.TryGetProperty("http", out _)).GetProperty("headers");
        Assert.Equal(("7", "synthetic-key", "2026-07-28", "tools/call", "echo"), (headers.GetProperty("X-Tenant").GetString(),
            headers.GetProperty("X-Api-Key").GetString(), headers.GetProperty("MCP-Protocol-Version").GetString(),
            headers.GetProperty("Mcp-Method").GetString(), headers.GetProperty("Mcp-Name").GetString()));
        Assert.All(job.Log, line => Assert.DoesNotContain("synthetic-key", line));
    }

    [Fact]
    public async Task ARefusedCredentialIsNoReasonToTryAnOlderProtocol()
    {
        using var server = Server.Http(null, "--key", "synthetic-key");
        Assert.Contains("401", (await new Job(server.Scope(new ListMcpTools()), server.Allow()).Fails<McpConnectionException>()).Message);
        Assert.Single(server.Received);
    }

    [Fact]
    public async Task ALegacySessionEndsWithTheScope()
    {
        using var server = Server.Http(Server.Legacy);
        await new Job(server.Scope(new ListMcpTools()), server.Allow()).Succeeds();
        var requests = server.Received.Where(item => item.TryGetProperty("http", out _)).ToArray();
        Assert.Equal("DELETE", requests[^1].GetProperty("http").GetString());
        var session = requests[^1].GetProperty("headers").GetProperty("Mcp-Session-Id").GetString();
        Assert.Equal(session, requests[^2].GetProperty("headers").GetProperty("Mcp-Session-Id").GetString());
    }

    [Theory, InlineData(McpProtocolVersion.V2026_07_28, Server.Legacy), InlineData(McpProtocolVersion.V2025_11_25, Server.Modern),
        InlineData(McpProtocolVersion.V2025_11_25, Server.Older)]
    public async Task APinnedRevisionIsNotNegotiatedAway(McpProtocolVersion pin, string version)
    {
        foreach (var server in new[] { Server.Http(version), Server.Stdio(version) })
        {
            using (server)
            {
                var scope = server.Scope(new ListMcpTools());
                scope.ProtocolVersion = pin;
                await new Job(scope, server.Allow()).Fails<McpConnectionException>();
                Assert.DoesNotContain("tools/list", server.Methods);
            }
        }
    }

    [Fact]
    public async Task APinSelectsTheOlderRevisionOfAServerWithBoth()
    {
        using var server = Server.Http();
        var scope = server.Scope(new ListMcpTools());
        scope.ProtocolVersion = McpProtocolVersion.V2025_11_25;
        await new Job(scope, server.Allow()).Succeeds();
        Assert.DoesNotContain("server/discover", server.Methods);
        Assert.Contains("initialize", server.Methods);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task AToolGetsItsArgumentInAHeader(bool listed)
    {
        using var server = Server.Http();
        var text = new Slot<string>();
        var call = new CallMcpTool { Tool = "region", ArgumentsJson = """{"region":"Köln"}""", Text = text.Out };
        var job = new Job(listed ? server.Scope(new ListMcpTools(), call) : server.Scope(call), server.Allow("region"));
        await job.Succeeds();
        Assert.Equal("Region: Köln", text.Value);
        // Without the list the server refuses the first attempt before the tool sees it, and the client looks the rule up.
        Assert.Single(server.Methods, method => method == "tools/call");
        Assert.Equal(listed ? 2 : 1, job.Records.Length);
        var headers = server.Received.Last(item => item.TryGetProperty("http", out _)).GetProperty("headers");
        Assert.Equal("=?base64?S8O2bG4=?=", headers.GetProperty("Mcp-Param-Region").GetString());
    }

    [Fact]
    public async Task ToolsWithInvalidHeaderRulesAreLeftOutWithAWarning()
    {
        var tools = Answer(2, """{"resultType":"complete","tools":[{"name":"good","inputSchema":{"type":"object"}},""" +
            """{"name":"bad\n1","inputSchema":{"type":"object","properties":{"a":{"type":"object","x-mcp-header":"A"}}}}]}""");
        var replies = new OutboundTestServer.Replies((200, Discovered), (200, tools));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var (scope, allowed, _) = Call(server);
        var list = new Slot<McpTool[]>();
        scope.Body!.Handler = new ListMcpTools { Tools = list.Out };
        var job = new Job(scope, allowed);
        await job.Succeeds();
        Assert.Equal("good", Assert.Single(list.Value).Name);
        Assert.Contains("bad?1", Assert.Single(job.Log, line => line.Contains("SUPER-D028")));
    }

    // The scope learns the rules from a list, or after the server missed a header.
    [Theory, InlineData(true), InlineData(false)]
    public async Task AToolWithInvalidHeaderRulesIsNotCalled(bool listed)
    {
        const string bad = """{"name":"echo","inputSchema":{"type":"object","properties":{"count":{"type":"number","x-mcp-header":"Count"}}}}""";
        var steps = new Queue<(int, string, string)>([(200, "", Discovered)]);
        if (!listed) steps.Enqueue((400, "", """{"jsonrpc":"2.0","id":2,"error":{"code":-32020,"message":"Header mismatch"}}"""));
        steps.Enqueue((200, "", Answer(listed ? 2 : 3, $"{{\"resultType\":\"complete\",\"tools\":[{{\"name\":\"good\",\"inputSchema\":{{}}}},{bad}]}}")));
        // Only the other tool may still get here.
        steps.Enqueue((200, "", Text(listed ? 3 : 4, "fine")));
        var requests = new List<(string[] Headers, string Body)>();
        await using var server = new OutboundTestServer { Reply = Script(steps, requests) };
        var (scope, allowed, text) = Call(server);
        var call = (CallMcpTool)scope.Body!.Handler;
        var body = new System.Activities.Statements.Sequence();
        if (listed)
        {
            body.Activities.Add(new ListMcpTools());
            body.Activities.Add(new CallMcpTool { Tool = "good", Text = text.Out });
        }
        call.Text = null;
        body.Activities.Add(call);
        scope.Body.Handler = body;
        var job = new Job(scope, allowed);
        var error = await job.Fails<McpConnectionException>();
        Assert.Contains("'echo'", error.Message);
        Assert.Contains("invalid rules for HTTP headers", error.Message);
        string[] expected = listed ? ["server/discover", "tools/list", "tools/call good"] : ["server/discover", "tools/call echo", "tools/list"];
        Assert.Equal(expected, requests.Select(request => $"{Header(request, "Mcp-Method")} {Header(request, "Mcp-Name")}".TrimEnd()));
        Assert.Equal("failed", Job.Field(job.Records[^1], TelemetrySchema.Prefix + "ai.outcome"));
        if (listed) Assert.Equal("fine", text.Value);
    }

    [Fact]
    public async Task ClientCredentialsGetOneTokenForTheScopeAndANewOneAfter401()
    {
        var replies = new OutboundTestServer.Replies((200, Token), (200, Discovered), (401, ""), (200, Token.Replace("synthetic-access", "synthetic-second")), (200, Text(2, "a")));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var (scope, allowed, text) = Call(server);
        (scope.TokenEndpoint, scope.ClientId, scope.ClientSecret, scope.Scopes) =
            (new Uri(server.Endpoint, "/token").AbsoluteUri, "fixture", In(Job.Secret("synthetic-secret")), "tools.read");
        var job = new Job(scope, allowed);
        await job.Succeeds();
        Assert.Equal("a", text.Value);
        Assert.Equal(["/token", "/probe", "/probe", "/token", "/probe"], replies.Requests.Select(request => request.Headers[0].Split(' ')[1]));
        Assert.Equal("Basic " + Convert.ToBase64String("fixture:synthetic-secret"u8), Header(replies.Requests[0], "Authorization"));
        var form = replies.Requests[0].Body.Split('&').Select(Uri.UnescapeDataString).ToArray();
        Assert.Equal(["grant_type=client_credentials", "resource=" + server.Endpoint.AbsoluteUri, "scope=tools.read"], form.Order());
        Assert.Equal(["Bearer synthetic-access", "Bearer synthetic-access", "Bearer synthetic-second"],
            new[] { 1, 2, 4 }.Select(i => Header(replies.Requests[i], "Authorization")));
        Assert.Contains("io.modelcontextprotocol/oauth-client-credentials", replies.Requests[1].Body);
        Assert.All(job.Log, line => Assert.DoesNotContain("synthetic-", line));
        Assert.Single(job.Records);
    }

    [Fact]
    public async Task ARefusedTokenRequestNamesOnlyTheError()
    {
        var replies = new OutboundTestServer.Replies((401, """{"error":"invalid_client","error_description":"synthetic detail"}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var (scope, allowed, _) = Call(server);
        (scope.TokenEndpoint, scope.ClientId, scope.ClientSecret) = (server.Endpoint.AbsoluteUri, "fixture", In(Job.Secret("synthetic-secret")));
        var error = await new Job(scope, allowed).Fails<McpConnectionException>();
        Assert.StartsWith("No access token", error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public async Task ABearerTokenIsSentAndTwoKindsOfCredentialsAreAMistake()
    {
        var replies = new OutboundTestServer.Replies((200, Discovered), (200, Text(2, "a")));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var (scope, allowed, _) = Call(server);
        scope.BearerToken = In(Job.Secret("synthetic-token"));
        await new Job(scope, allowed).Succeeds();
        Assert.All(replies.Requests, request => Assert.Equal("Bearer synthetic-token", Header(request, "Authorization")));

        (scope, allowed, _) = Call(server);
        scope.BearerToken = In(Job.Secret("synthetic-token"));
        (scope.TokenEndpoint, scope.ClientId, scope.ClientSecret) = (server.Endpoint.AbsoluteUri, "fixture", In(Job.Secret("synthetic-secret")));
        Assert.Contains("only one", (await new Job(scope, allowed).Fails<McpException>()).Message);
        Assert.Equal(2, replies.Requests.Count);
    }

    [Fact]
    public async Task ALostSessionStartsAgainOnce()
    {
        var steps = new Queue<(int, string, string)>(
        [
            (400, "", ""), (200, "Mcp-Session-Id: first\r\n", Answer(2, """{"protocolVersion":"2025-11-25","capabilities":{}}""")), (202, "", ""), (404, "", ""),
            (200, "Mcp-Session-Id: second\r\n", Answer(4, """{"protocolVersion":"2025-11-25","capabilities":{}}""")), (202, "", ""),
            (200, "", Text(5, "again")), (200, "", "")
        ]);
        var requests = new List<(string[] Headers, string Body)>();
        await using var server = new OutboundTestServer { Reply = Script(steps, requests) };
        var (scope, allowed, text) = Call(server);
        var job = new Job(scope, allowed);
        await job.Succeeds();
        Assert.Equal("again", text.Value);
        Assert.Equal([null, null, "first", "first", null, "second", "second", "second"], requests.Select(request => Header(request, "Mcp-Session-Id")));
        Assert.Single(job.Records);
    }

    [Fact]
    public async Task BranchesThatLoseTheirSessionTogetherGoOn()
    {
        var sessions = new List<string>();
        int refused = 0;
        await using var server = new OutboundTestServer { Reply = async (stream, headers, token) =>
        {
            var length = headers.FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var body = new byte[length == null ? 0 : int.Parse(length.Split(':')[1])];
            await stream.ReadExactlyAsync(body, token);
            var message = body.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(body);
            string method = body.Length == 0 ? "DELETE" : message.GetProperty("method").GetString()!;
            string? session = Header((headers, ""), "Mcp-Session-Id");
            // The answer to the first call waits until the other one has connected. This server takes one after the other,
            // so the second 404 arrives while the first branch already starts the new session.
            if (method == "tools/call" && refused == 0) await Task.Delay(500, token);
            var (code, extra, text) = method switch
            {
                "server/discover" => (400, "", ""),
                "initialize" => (200, $"Mcp-Session-Id: s{sessions.Count + 1}\r\n",
                    Answer(message.GetProperty("id").GetInt64(), """{"protocolVersion":"2025-11-25","capabilities":{}}""")),
                "tools/call" when session != "s2" => (404, "", ""),
                "tools/call" => (200, "", Text(message.GetProperty("id").GetInt64(), "again")),
                _ => (202, "", "")
            };
            if (method == "initialize") sessions.Add(session ?? "none");
            if (code == 404) refused++;
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {code} Reply\r\nContent-Type: application/json\r\n{extra}" +
                $"Content-Length: {Encoding.UTF8.GetByteCount(text)}\r\nConnection: close\r\n\r\n{text}"), token);
        } };
        var (scope, allowed, _) = Call(server);
        Slot<string>[] texts = [new(), new()];
        scope.Body!.Handler = new System.Activities.Statements.Parallel
        {
            Branches = { new CallMcpTool { Tool = "echo", Text = texts[0].Out }, new CallMcpTool { Tool = "echo", Text = texts[1].Out } }
        };
        await new Job(scope, allowed).Succeeds();
        Assert.Equal(["again", "again"], texts.Select(text => text.Value));
        // One new handshake for both, and it does not name the old session.
        Assert.Equal((2, "none none"), (refused, string.Join(" ", sessions)));
    }

    [Fact]
    public async Task AllPagesOfAListShareOneLimit()
    {
        string large = new('x', McpLimits.MessageBytes / 3);
        int page = 0;
        await using var server = new OutboundTestServer { Reply = async (stream, headers, token) =>
        {
            var length = headers.First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var body = new byte[int.Parse(length.Split(':')[1])];
            await stream.ReadExactlyAsync(body, token);
            var text = page++ == 0 ? Discovered : Answer(JsonSerializer.Deserialize<JsonElement>(body).GetProperty("id").GetInt64(),
                $"{{\"resultType\":\"complete\",\"nextCursor\":\"{page}\",\"tools\":[{{\"name\":\"t{page}\",\"description\":\"{large}\",\"inputSchema\":{{}}}}]}}");
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {text.Length}\r\nConnection: close\r\n\r\n{text}"), token);
        } };
        var (scope, allowed, _) = Call(server);
        scope.Body!.Handler = new ListMcpTools();
        Assert.Contains("more than 16 MiB for tools/list", (await new Job(scope, allowed).Fails<McpConnectionException>()).Message);
        // Two pages fit, and nobody asks for a fourth one.
        Assert.Equal(4, page);
    }

    [Fact]
    public async Task AStreamCanHaveNoticesAndServerRequestsBeforeTheAnswer()
    {
        const string events = ": hello\nid: 1\ndata:\n\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{}}\n\n" +
            "event: message\r\ndata: {\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"sampling/createMessage\",\"params\":{}}\r\n\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":3,\"result\":\ndata: {\"content\":[{\"type\":\"text\",\"text\":\"late\"}]}}\n\n";
        var steps = new Queue<(int, string, string)>(
        [
            (405, "", ""), (200, "", Answer(2, """{"protocolVersion":"2025-06-18","capabilities":{}}""")), (202, "", ""),
            (200, "Content-Type: text/event-stream\r\n", events), (202, "", "")
        ]);
        var requests = new List<(string[] Headers, string Body)>();
        await using var server = new OutboundTestServer { Reply = Script(steps, requests) };
        var (scope, allowed, text) = Call(server);
        await new Job(scope, allowed).Succeeds();
        Assert.Equal("late", text.Value);
        // The client has no model to offer.
        Assert.Contains("-32601", requests[^1].Body);
    }

    // The server keeps the connection open, so the answer must not wait for what follows its last line break.
    [Theory, InlineData("\r"), InlineData("\n"), InlineData("\r\n"), InlineData("\n", "\uFEFF")]
    public async Task AStreamCanUseEveryLineBreak(string end, string? mark = null)
    {
        string events = $"{mark ?? ": hello" + end}data: {{\"jsonrpc\":\"2.0\",\"id\":2,{end}data: \"result\":{{\"content\":[{{\"type\":\"text\",\"text\":\"a\"}}]}}}}{end}{end}";
        int requests = 0;
        await using var server = new OutboundTestServer { Reply = async (stream, headers, token) =>
        {
            var length = headers.First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            await stream.ReadExactlyAsync(new byte[int.Parse(length.Split(':')[1])], token);
            bool first = requests++ == 0;
            await stream.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n" + (first
                ? $"Content-Type: application/json\r\nContent-Length: {Discovered.Length}\r\n\r\n{Discovered}" : $"Content-Type: text/event-stream\r\n\r\n{events}")), token);
            if (!first) await Task.Delay(Timeout.Infinite, token);
        } };
        var (scope, allowed, text) = Call(server);
        await new Job(scope, allowed).Succeeds();
        Assert.Equal("a", text.Value);
    }

    public static TheoryData<int, string, string, string> Broken => new()
    {
        { 200, "", Answer(9, "{}"), "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":[]}""", "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":{"resultType":"task"}}""", "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":{"resultType":"complete","content":"text"}}""", "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":{"resultType":"complete","content":[],"isError":"true"}}""", "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":{"resultType":"complete","content":[],"isError":1}}""", "invalid answer" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":{"resultType":"input_required"}}""", "more input" },
        { 200, "", """{"jsonrpc":"2.0","id":2,"result":""" + new string('[', 80) + new string(']', 80) + "}", "invalid answer" },
        { 200, "Content-Type: text/html\r\n", "<p>synthetic portal</p>", "not like an MCP server" },
        { 200, "Content-Type: text/event-stream\r\n", ": nothing\n\n", "closed the connection" },
        { 302, "Location: https://127.0.0.1:1/\r\n", "", "redirects" },
        { 500, "", "synthetic detail", "HTTP status 500" },
        { 404, "", "", "HTTP status 404" },
    };

    [Theory, MemberData(nameof(Broken))]
    public async Task ABrokenAnswerFailsTheCallAndIsRecorded(int status, string header, string body, string expected)
    {
        var requests = new List<(string[] Headers, string Body)>();
        await using var server = new OutboundTestServer { Reply = Script(new([(200, "", Discovered), (status, header, body)]), requests) };
        var (scope, allowed, _) = Call(server);
        var job = new Job(scope, allowed);
        var error = await job.Fails<McpConnectionException>();
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
        Assert.Equal("failed", Job.Field(Assert.Single(job.Records), TelemetrySchema.Prefix + "ai.outcome"));
        Assert.Equal(2, requests.Count);
    }

    [Theory, InlineData("", "completed"), InlineData(""","isError":null""", "completed"), InlineData(""","isError":false""", "completed"), InlineData(""","isError":true""", "failed")]
    public async Task TheAnswerSaysWhetherTheToolFailed(string field, string outcome)
    {
        var answer = $$$"""{"jsonrpc":"2.0","id":2,"result":{"resultType":"complete","content":[]{{{field}}}}}""";
        await using var server = new OutboundTestServer { Reply = Script(new([(200, "", Discovered), (200, "", answer)]), new()) };
        var (scope, allowed, _) = Call(server);
        var job = new Job(scope, allowed);
        await job.Succeeds();
        Assert.Equal(outcome, Job.Field(Assert.Single(job.Records), TelemetrySchema.Prefix + "ai.outcome"));
    }

    [Theory]
    [InlineData("http://mcp.example.com/mcp")]
    [InlineData("https://user@mcp.example.com/mcp")]
    [InlineData("https://mcp.example.com/mcp#top")]
    [InlineData("ftp://mcp.example.com/mcp")]
    [InlineData("mcp.example.com")]
    public async Task AUrlNeedsHttps(string url)
    {
        var scope = new McpClientScope { Transport = McpServerTransport.StreamableHttp, Url = url, Body = new() { Handler = Step(() => { }) } };
        Assert.Contains("needs https", (await new Job(scope, null).Fails<McpException>()).Message);
    }

    [Theory, InlineData("Mcp-Method", "x"), InlineData("Host", "x"), InlineData("Bad Name", "x"), InlineData("X-A", "a\r\nX-B: b"), InlineData("Cookie", "ä")]
    public async Task AHeaderOfTheProtocolOrWithALineBreakIsAMistake(string name, string value)
    {
        using var server = Server.Http();
        var scope = server.Scope(new ListMcpTools());
        scope.Headers = In(new Dictionary<string, string> { [name] = value });
        Assert.Contains("A header", (await new Job(scope, server.Allow()).Fails<McpException>()).Message);
        Assert.Empty(server.Received);
    }

    private static Func<Stream, string[], CancellationToken, Task> Script(Queue<(int Code, string Header, string Body)> steps,
        List<(string[] Headers, string Body)> requests) => async (stream, headers, token) =>
    {
        var length = headers.FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        var body = new byte[length == null ? 0 : int.Parse(length.Split(':')[1])];
        await stream.ReadExactlyAsync(body, token);
        requests.Add((headers, Encoding.UTF8.GetString(body)));
        var (code, header, text) = steps.Dequeue();
        if (!header.Contains("Content-Type")) header += "Content-Type: application/json\r\n";
        var bytes = Encoding.UTF8.GetBytes(text);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Reply\r\n{header}Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), token);
        await stream.WriteAsync(bytes, token);
    };
}
