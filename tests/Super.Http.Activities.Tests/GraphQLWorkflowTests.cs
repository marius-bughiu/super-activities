using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Reflection;
using System.Security;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class GraphQLWorkflowTests : IDisposable
{
    private const string Settings = "SUPER_EXTENSIONS_OUTBOUND_HTTP";
    private const string Disabled = "SUPER_DISABLED";
    private const string Operation = "query Find($text: String, $after: String) {\n  viewer { orders(filter: $text, after: $after) { nodes { id } pageInfo { hasNextPage endCursor } } }\n}";
    private const string First = """{"data":{"viewer":{"orders":{"nodes":[{"id":1},null],"pageInfo":{"hasNextPage":true,"endCursor":"a\"雪"}}}}}""";
    private const string Last = """{"data":{"viewer":{"orders":{"nodes":[{"id":2},{"id":3}],"pageInfo":{"hasNextPage":false,"endCursor":null}}}}}""";
    private const string Errors = """[{"message":"synthetic-message","path":["orders",1,"id"],"extensions":{"code":"denied"}},{"message":"second"}]""";
    private const string Partial = """{"orders":[{"id":"synthetic-result"},null]}""";
    private readonly string? _previousSettings = Environment.GetEnvironmentVariable(Settings);
    private readonly string? _previousDisabled = Environment.GetEnvironmentVariable(Disabled);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Settings, _previousSettings);
        Environment.SetEnvironmentVariable(Disabled, _previousDisabled);
    }

    private static SendGraphQLRequest Request(OutboundTestServer server, bool pages = false, int timeout = 10000)
    {
        Environment.SetEnvironmentVariable(Settings, JsonSerializer.Serialize(
            new { proxyMode = "none", caBundle = server.Bundle, minimumTls = "1.2", requestTimeoutMs = timeout }));
        return new()
        {
            Endpoint = server.Endpoint.AbsoluteUri,
            Query = Operation,
            ConnectionPath = pages ? "viewer.orders" : ""
        };
    }

    private static IDictionary<string, object> Invoke(Activity step) => WorkflowInvoker.Invoke(step, TimeSpan.FromSeconds(15));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostsStructuredVariablesWithoutStringSubstitution(bool json)
    {
        var replies = new OutboundTestServer.Replies((200, First));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server);
        const string text = "quoted \"line\"\nback\\slash Ț雪🚀";
        var variables = new Dictionary<string, object> { ["text"] = text, ["after"] = null!, ["values"] = new object?[] { true, 3, null } };
        if (json) step.VariablesJson = JsonSerializer.Serialize(variables);
        else step.Variables = new(_ => variables);
        string query = Operation + "\n# \"雪\"";
        step.Query = query;
        step.OperationName = "Find";
        step.Headers = new(_ => new Dictionary<string, string> { { "X-Example", "fixture" } });
        step.AccessToken = new(_ => SigningInput.Secure("synthetic-token"));
        step.TimeoutMs = 5000;

        var result = Invoke(step);
        var sent = Assert.Single(replies.Requests);
        Assert.Equal("POST", server.Method);
        Assert.Contains("Content-Type: application/json; charset=utf-8", sent.Headers);
        Assert.Contains("Authorization: Bearer synthetic-token", sent.Headers);
        Assert.Contains("X-Example: fixture", sent.Headers);
        using var request = JsonDocument.Parse(sent.Body);
        Assert.Equal(query, request.RootElement.GetProperty("query").GetString());
        Assert.Equal("Find", request.RootElement.GetProperty("operationName").GetString());
        var values = request.RootElement.GetProperty("variables");
        Assert.Equal(text, values.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, values.GetProperty("after").ValueKind);
        Assert.Equal("[true,3,null]", values.GetProperty("values").GetRawText());
        using var response = JsonDocument.Parse(First);
        Assert.Equal(response.RootElement.GetProperty("data").GetRawText(), result["DataJson"]);
        Assert.Equal(false, result["Truncated"]);
    }

    [Fact]
    public async Task OmitsUnsetFieldsAndKeepsExplicitNullData()
    {
        var replies = new OutboundTestServer.Replies((200, """{"data":null,"errors":[]}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server);
        step.Headers = new(_ => new Dictionary<string, string> { { "Authorization", "Custom synthetic-key" } });
        Assert.Equal("null", Invoke(step)["DataJson"]);
        var sent = Assert.Single(replies.Requests);
        Assert.Contains("Authorization: Custom synthetic-key", sent.Headers);
        using var doc = JsonDocument.Parse(sent.Body);
        Assert.Equal("query", Assert.Single(doc.RootElement.EnumerateObject()).Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData(Partial)]
    public async Task PreservesServerDetailsOutsideExceptionTextEvenOnLaterPages(string? data)
    {
        string failure = "{\"errors\":" + Errors + (data == null ? "" : ",\"data\":" + data) + "}";
        var replies = new OutboundTestServer.Replies((200, First), (200, failure));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var error = Assert.Throws<GraphQLException>(() => Invoke(Request(server, pages: true)));
        Assert.Equal(2, replies.Requests.Count);
        Assert.Equal(Errors, error.ErrorsJson);
        Assert.Equal(data, error.PartialDataJson);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task HttpFailureTakesPrecedenceWithoutRetryOrResponseText(int code)
    {
        var replies = new OutboundTestServer.Replies((code, "{\"errors\":" + Errors + "}"));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var error = Assert.Throws<HttpRequestException>(() => Invoke(Request(server)));
        Assert.Equal((HttpStatusCode)code, error.StatusCode);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.DoesNotContain(server.Endpoint.AbsoluteUri, error.ToString());
        Assert.Null(error.InnerException);
        Assert.Single(replies.Requests);
    }

    [Theory]
    [InlineData(10, 10, 2, """[{"id":1},null,{"id":2},{"id":3}]""", false)]
    [InlineData(1, 10, 1, """[{"id":1},null]""", true)]
    [InlineData(10, 2, 1, """[{"id":1},null]""", true)]
    [InlineData(10, 3, 2, """[{"id":1},null,{"id":2}]""", true)]
    [InlineData(2, 4, 2, """[{"id":1},null,{"id":2},{"id":3}]""", false)]
    public async Task StopsAtEitherLimitAndReportsOnlyActualTruncation(int pages, int items, int calls, string expected, bool truncated)
    {
        var replies = new OutboundTestServer.Replies((200, First), (200, Last));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server, pages: true);
        var original = new Dictionary<string, object> { ["text"] = "fixed", ["after"] = null! };
        step.Variables = new(_ => original);
        step.MaxPages = pages;
        step.MaxItems = items;
        var result = Invoke(step);
        Assert.Equal(expected, result["DataJson"]);
        Assert.Equal(truncated, result["Truncated"]);
        Assert.Null(original["after"]);
        Assert.Equal(calls, replies.Requests.Count);
        for (int i = 0; i < calls; i++)
        {
            using var request = JsonDocument.Parse(replies.Requests[i].Body);
            var variables = request.RootElement.GetProperty("variables");
            Assert.Equal("fixed", variables.GetProperty("text").GetString());
            Assert.Equal(i == 0 ? null : "a\"雪", variables.GetProperty("after").GetString());
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    public async Task DetectsCyclesIncludingTheInitialCursor(bool supplied, int requests)
    {
        var replies = new OutboundTestServer.Replies((200, First), (200, First.Replace("雪", "B")), (200, First));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server, pages: true);
        if (supplied) step.VariablesJson = """{"after":"a\"雪"}""";
        var error = Assert.Throws<GraphQLResponseException>(() => Invoke(step));
        Assert.Contains("repeated cursor", error.Message);
        Assert.DoesNotContain("雪", error.ToString());
        Assert.Equal(requests, replies.Requests.Count);
    }

    [Theory]
    [InlineData(2, 10, false)]
    [InlineData(10, 4, false)]
    [InlineData(10, 3, false)]
    [InlineData(1, 10, true)]
    public async Task RejectsRepeatedCursorsEvenAtALimit(int pages, int items, bool supplied)
    {
        var replies = new OutboundTestServer.Replies((200, First), (200, First), (200, Last));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server, pages: true);
        step.MaxPages = pages;
        step.MaxItems = items;
        if (supplied) step.VariablesJson = """{"after":"a\"雪"}""";
        var error = Assert.Throws<GraphQLResponseException>(() => Invoke(step));
        Assert.Contains("repeated cursor", error.Message);
        Assert.DoesNotContain("雪", error.ToString());
        Assert.Equal(supplied ? 1 : 2, replies.Requests.Count);
    }

    [Theory]
    [InlineData("""{"hasNextPage":true}""", "start", true)]
    [InlineData("""{"hasNextPage":true,"endCursor":null}""", "start", true)]
    [InlineData("""{"hasNextPage":true,"endCursor":""}""", "", true)]
    [InlineData("""{"hasNextPage":false,"endCursor":"start"}""", "start", false)]
    public async Task NeedsNoContinuationAtALimitOrOnTheFinalPage(string info, string after, bool truncated)
    {
        string body = """{"data":{"_Viewer2":{"Orders_1":{"nodes":[{"id":1}],"pageInfo":""" + info + "}}}}";
        var replies = new OutboundTestServer.Replies((200, body));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server, pages: true);
        step.Query = Operation.Replace("viewer", "_Viewer2: viewer").Replace("orders", "Orders_1: orders");
        step.ConnectionPath = "_Viewer2.Orders_1";
        step.VariablesJson = JsonSerializer.Serialize(new { after });
        step.MaxPages = 1;
        step.MaxItems = 1;
        var result = Invoke(step);
        Assert.Equal("""[{"id":1}]""", result["DataJson"]);
        Assert.Equal(truncated, result["Truncated"]);
        Assert.Single(replies.Requests);
    }

    [Theory]
    [InlineData("viewer.orders[0]")]
    [InlineData("viewer. orders")]
    [InlineData("viewer.0orders")]
    [InlineData("viewer.ordérs")]
    [InlineData("viewer.orders\n")]
    [InlineData("synthetic-value.orders")]
    public async Task RejectsInvalidFieldNamesBeforePosting(string path)
    {
        var replies = new OutboundTestServer.Replies((200, Last));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server, pages: true);
        step.ConnectionPath = path;
        var error = Record.Exception(() => Invoke(step));
        Assert.Empty(replies.Requests);
        Assert.IsType<GraphQLInputException>(error);
        Assert.DoesNotContain(path, error.ToString());
    }

    [Theory]
    [InlineData("null", "connection path")]
    [InlineData("""{"viewer":null}""", "connection path")]
    [InlineData("""{"viewer":{"synthetic-field":1}}""", "connection path")]
    [InlineData("""{"viewer":{"orders":null}}""", "connection path")]
    [InlineData("""{"viewer":{"orders":{}}}""", "nodes")]
    [InlineData("""{"viewer":{"orders":{"nodes":"synthetic-value"}}}""", "nodes")]
    [InlineData("""{"viewer":{"orders":{"nodes":[]}}}""", "pageInfo")]
    [InlineData("""{"viewer":{"orders":{"nodes":[],"pageInfo":null}}}""", "pageInfo")]
    [InlineData("""{"viewer":{"orders":{"nodes":[],"pageInfo":{}}}}""", "hasNextPage")]
    [InlineData("""{"viewer":{"orders":{"nodes":[],"pageInfo":{"hasNextPage":"synthetic-value"}}}}""", "hasNextPage")]
    [InlineData("""{"viewer":{"orders":{"nodes":[],"pageInfo":{"hasNextPage":true}}}}""", "endCursor")]
    [InlineData("""{"viewer":{"orders":{"nodes":[],"pageInfo":{"hasNextPage":true,"endCursor":null}}}}""", "endCursor")]
    public async Task IdentifiesInvalidConnectionFieldsWithoutEchoingTheResponse(string data, string field)
    {
        var replies = new OutboundTestServer.Replies((200, "{\"data\":" + data + ",\"extensions\":\"synthetic-value\"}"));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var error = Assert.ThrowsAny<InvalidOperationException>(() => Invoke(Request(server, pages: true)));
        Assert.Contains(field, error.Message);
        Assert.DoesNotContain("viewer", error.Message);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Single(replies.Requests);
    }

    [Theory]
    [InlineData("synthetic-malformed")]
    [InlineData("""{"errors":"synthetic-error"}""")]
    [InlineData("""{"data":{},"data":null}""")]
    [InlineData("""{"extensions":{}}""")]
    public async Task RejectsInvalidEnvelopesWithoutContinuing(string body)
    {
        var replies = new OutboundTestServer.Replies((200, body));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var error = Assert.ThrowsAny<InvalidOperationException>(() => Invoke(Request(server, pages: true)));
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Single(replies.Requests);
    }

    [Fact]
    public async Task RejectsUnsafeOrAmbiguousInputsBeforeSending()
    {
        await using var server = new OutboundTestServer();
        var variables = new Dictionary<string, object>();
        var headers = new Dictionary<string, string>();
        void Reject(Action<SendGraphQLRequest> change)
        {
            var step = Request(server, pages: true);
            change(step);
            var error = Assert.Throws<GraphQLInputException>(() => Invoke(step));
            Assert.DoesNotContain("synthetic-", error.ToString());
            Assert.Null(error.InnerException);
        }

        Reject(step => step.Endpoint = server.Proxy.AbsoluteUri);
        Reject(step => step.Endpoint = server.Endpoint + "?key=synthetic-secret");
        Reject(step => step.Query = " ");
        Reject(step => step.VariablesJson = """{"key":"synthetic-secret","key":null}""");
        Reject(step => step.VariablesJson = "[]");
        Reject(step => step.ConnectionPath = " ");
        Reject(step => step.ConnectionPath = "viewer..orders");
        Reject(step => step.VariablesJson = """{"after":42}""");
        Reject(step => { step.Variables = new(_ => variables); step.VariablesJson = "{}"; });
        Reject(step => step.MaxPages = 0);
        Reject(step => step.MaxItems = 100001);
        Reject(step => step.TimeoutMs = -1);
        Reject(step => step.AccessToken = new(_ => (SecureString)null!));
        Reject(step => step.AccessToken = new(_ => SigningInput.Secure("synthetic-token\r\ninjected")));
        foreach (var name in new[] { "Host", "Content-Length", "Transfer-Encoding", "Proxy-Authorization", "X-Test", "aUthorization", "Bad Name" })
        {
            headers.Clear();
            headers[name] = name == "X-Test" ? "synthetic-secret\ninjected" : "synthetic-secret";
            Reject(step =>
            {
                step.AccessToken = new(_ => SigningInput.Secure("synthetic-token"));
                step.Headers = new(_ => headers);
            });
        }
        Assert.Null(server.Method);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidOrDisabledOutboundSettingsNeverFallBack(bool disabled)
    {
        await using var server = new OutboundTestServer();
        var step = Request(server);
        if (disabled) Environment.SetEnvironmentVariable(Disabled, "true");
        else Environment.SetEnvironmentVariable(Settings, """{"proxyMode":"synthetic-invalid"}""");
        var error = Assert.Throws<InvalidOperationException>(() => Invoke(step));
        Assert.Contains("Super.Extensions.OutboundHttp", error.Message);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task UnreadableTokenCannotFallBackToAnonymousAccess()
    {
        await using var server = new OutboundTestServer();
        var step = Request(server);
        var token = SigningInput.Secure("synthetic-token");
        token.Dispose();
        step.AccessToken = new(_ => token);
        var error = Assert.Throws<ArgumentException>(() => Invoke(step));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Null(server.Method);
    }

    [Fact]
    public async Task RedirectCannotForwardTheRequestOrCredentials()
    {
        int calls = 0;
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, _, token) =>
            {
                calls++;
                await stream.WriteAsync("HTTP/1.1 307 synthetic-reason\r\nLocation: /other\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            }
        };
        var step = Request(server);
        step.AccessToken = new(_ => SigningInput.Secure("synthetic-token"));
        var error = Assert.Throws<HttpRequestException>(() => Invoke(step));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, error.StatusCode);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RejectsWrongServerIdentityWithoutDisclosingTransportDetails()
    {
        await using var server = new OutboundTestServer(wrongHost: true);
        var error = Assert.Throws<HttpRequestException>(() => Invoke(Request(server)));
        Assert.Null(server.Method);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(server.Endpoint.AbsoluteUri, error.ToString());
    }

    [Fact]
    public async Task LimitsTheEncodedRequestAndCombinedReplySize()
    {
        string padding = new(' ', 4 * 1024 * 1024);
        var replies = new OutboundTestServer.Replies((200, First + padding), (200, Last + padding));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var step = Request(server);
        step.Query = new string('"', 1024 * 1024);
        Assert.Contains("1 MiB", Assert.Throws<GraphQLInputException>(() => Invoke(step)).Message);
        Assert.Empty(replies.Requests);
        Assert.Contains("8 MiB", Assert.Throws<GraphQLResponseException>(() => Invoke(Request(server, pages: true))).Message);
        Assert.Equal(2, replies.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TimeoutCoversTheBodyWithAnOverrideOrTheProfileDefault(bool useOverride)
    {
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, _, token) =>
            {
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\n{"u8.ToArray(), token);
                await stream.CopyToAsync(Stream.Null, token);
            }
        };
        var step = Request(server, timeout: useOverride ? 60000 : 1000);
        if (useOverride) step.TimeoutMs = 1000;
        Assert.Throws<TimeoutException>(() => Invoke(step));
        Assert.Equal("POST", server.Method);
    }

    [Fact]
    public async Task WorkflowCancellationDisconnectsThePendingRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new OutboundTestServer
        {
            Reply = async (stream, _, token) =>
            {
                started.TrySetResult();
                try { await stream.CopyToAsync(Stream.Null, token); }
                catch (IOException) { }
                disconnected.TrySetResult();
            }
        };
        var completed = new TaskCompletionSource<ActivityInstanceState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new WorkflowApplication(Request(server, timeout: 60000))
        {
            Completed = args => completed.TrySetResult(args.CompletionState)
        };
        app.Run();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        app.Cancel();
        Assert.Equal(ActivityInstanceState.Canceled, await completed.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OAuthHandoffAndGraphQLDetailsStayOutOfCapture(bool fail)
    {
        const string token = """{"access_token":"synthetic-token","token_type":"Bearer"}""";
        string body = "{\"data\":" + Partial + (fail ? ",\"errors\":" + Errors : "") + "}";
        var replies = new OutboundTestServer.Replies((200, token), (200, body));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        Variable<SecureString> access = new();
        var step = Request(server);
        step.AccessToken = access;
        step.Query = "query { synthetic } # synthetic-query";
        step.VariablesJson = """{"value":"synthetic-variable"}""";
        var root = new Sequence
        {
            Variables = { access },
            Activities =
            {
                new WriteLine { Text = "public-control" },
                new GetOAuthToken
                {
                    TokenEndpoint = server.Endpoint.AbsoluteUri, ClientId = "fixture",
                    ClientSecret = new(_ => SigningInput.Secure("synthetic-secret")), AccessToken = access
                },
                step
            }
        };
        var observer = new Observer();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var settings = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: settings);
        invoker.Extensions.Add(runtime);
        var error = Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(15)));
        if (fail) Assert.IsType<GraphQLException>(error);
        else Assert.Null(error);
        Assert.Equal(2, replies.Requests.Count);
        Assert.Contains("Authorization: Bearer synthetic-token", replies.Requests[1].Headers);
        Assert.Contains("public-control", observer.Entries);
        foreach (var value in observer.Entries.Concat(((RecordingExecutorRuntime)runtime).Messages))
            Assert.DoesNotContain("synthetic-", value);
        Assert.DoesNotContain("synthetic-", error?.ToString() ?? "");
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Capture";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        internal List<string> Entries { get; } = [];
        public void OnActivityStarted(ExtensionExecutionContext context) => OnActivityClosed(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Entries.AddRange(context.Arguments.Values.OfType<string>());
    }
}
