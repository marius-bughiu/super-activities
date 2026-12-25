using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;

namespace Super.Mcp.Activities;

/// <summary>Agrees on a protocol revision with one server and sends it requests.</summary>
internal sealed class McpSession(McpTransport transport, McpProtocolVersion pin, TimeSpan timeout, bool usesClientCredentials = false)
{
    private const string Meta = "io.modelcontextprotocol/";
    private static readonly string OwnVersion =
        typeof(McpSession).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";

    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly Dictionary<string, IReadOnlyList<MirroredArgument>> _mirrored = new(StringComparer.Ordinal);
    private long _id;

    internal string Version => transport.Link!.Version;

    /// <summary>Names of tools that the last list left out, because their definitions break the rules for headers. They cannot be called.</summary>
    internal IReadOnlyList<string> InvalidTools { get; private set; } = [];

    /// <summary>
    /// Asks a server for its revisions first. One that does not know the question is older and needs the handshake
    /// that the specification had until 2025-11-25.
    /// </summary>
    internal async Task ConnectAsync(TimeSpan limit, CancellationToken cancellation)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        time.CancelAfter(limit);
        try
        {
            transport.Link = pin switch
            {
                McpProtocolVersion.V2025_11_25 => await FinishAsync(await StartAsync(time.Token).ConfigureAwait(false), time.Token).ConfigureAwait(false),
                McpProtocolVersion.V2026_07_28 => Discovered(await DiscoverAsync(time.Token).ConfigureAwait(false))!,
                _ => await NegotiateAsync(limit, time.Token).ConfigureAwait(false)
            };
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new McpTimeoutException($"The MCP server was not ready within {Seconds(limit)} s.");
        }
    }

    private async Task<McpLink> NegotiateAsync(TimeSpan limit, CancellationToken cancellation)
    {
        // Ends the requests whose answers are not needed any more.
        using var open = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        // For an answer to the question that is on its way behind another one.
        var overlap = limit / 8;
        var question = DiscoverAsync(open.Token);
        Task<McpReply>? ping = null, handshake = null;
        try
        {
            // An old server can ignore a question that it does not know. A new one can still be starting, or npx downloads
            // it. A server that supports both stays with the old protocol after a handshake, so find out first whether it
            // is awake. Every server answers a ping, if only with an error, and it changes nothing.
            if (!await EndsWithinAsync(question, limit / 2, cancellation).ConfigureAwait(false))
            {
                ping = transport.SendAsync(new(Interlocked.Increment(ref _id), "ping", new JsonObject(), Link: null), open.Token);
                if (await EndsWithinAsync(Task.WhenAny(question, ping), limit / 4, cancellation).ConfigureAwait(false))
                    await EndsWithinAsync(question, overlap, cancellation).ConfigureAwait(false);
            }
            if (question.IsCompleted)
                return Discovered(await question.ConfigureAwait(false)) ??
                    await FinishAsync(await StartAsync(open.Token).ConfigureAwait(false), cancellation).ConfigureAwait(false);

            handshake = StartAsync(open.Token);
            await Task.WhenAny(question, handshake).ConfigureAwait(false);
            await EndsWithinAsync(handshake, overlap, cancellation).ConfigureAwait(false);
            // The server has settled on the old protocol, whatever it answers to the question.
            if (handshake.IsCompletedSuccessfully && handshake.Result.Result != null)
                return await FinishAsync(handshake.Result, cancellation).ConfigureAwait(false);
            // A code of the new protocol proves that the question has an answer.
            bool modern = handshake.IsCompletedSuccessfully && handshake.Result.Error is { } refusal && McpCode.IsModern(refusal.Code);
            await EndsWithinAsync(question, modern ? Timeout.InfiniteTimeSpan : overlap, cancellation).ConfigureAwait(false);
            if (question.IsCompletedSuccessfully && Discovered(question.Result) is { } link) return link;
            return await FinishAsync(await handshake.ConfigureAwait(false), cancellation).ConfigureAwait(false);
        }
        finally
        {
            open.Cancel();
            // Nobody waits for the others any more, also not for their failures.
            foreach (var task in new[] { question, ping, handshake })
                _ = task?.ContinueWith(static ended => ended.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    private static async Task<bool> EndsWithinAsync(Task work, TimeSpan time, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await Task.WhenAny(work, Task.Delay(time, stop.Token)).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        stop.Cancel();
        return work.IsCompleted;
    }

    private Task<McpReply> DiscoverAsync(CancellationToken cancellation) =>
        transport.SendAsync(Request("server/discover", new(), null, new(McpRevision.Modern)), cancellation);

    /// <summary>The current revision if the server speaks it, null if it needs the handshake.</summary>
    private McpLink? Discovered(McpReply reply)
    {
        bool modern = reply.Result != null || reply.Error is { } error && McpCode.IsModern(error.Code);
        var offered = reply.Result is { } result ? Versions(result, "supportedVersions")
            : reply.Error is { Code: McpCode.UnsupportedVersion, Data: { } data } ? Versions(data, "supported") : [];
        if (reply.Result != null && offered.Contains(McpRevision.Modern)) return new(McpRevision.Modern);

        if (pin == McpProtocolVersion.V2026_07_28 || modern && !offered.Any(McpRevision.IsLegacy))
            throw new McpConnectionException(modern && pin == McpProtocolVersion.Automatic
                ? "The MCP server supports none of the protocol revisions of this client."
                : $"The MCP server does not support the protocol revision {McpRevision.Modern}.");
        return null;
    }

    private static List<string?> Versions(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.Items(name) is { } items
            ? items.Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null).ToList() : [];

    private Task<McpReply> StartAsync(CancellationToken cancellation) =>
        transport.SendAsync(new(Interlocked.Increment(ref _id), "initialize", new JsonObject
        {
            ["protocolVersion"] = McpRevision.Legacy, ["capabilities"] = new JsonObject(), ["clientInfo"] = ClientInfo()
        }, Link: null), cancellation);

    private async Task<McpLink> FinishAsync(McpReply reply, CancellationToken cancellation)
    {
        if (reply.Result?.Text("protocolVersion", 32) is not { } version)
            throw new McpConnectionException("The MCP server refused to start a session." + (reply.Error is { } error ? $" Its error code is {error.Code}."
                : reply.Rejected is { } status ? $" Its HTTP status is {status}. Check the URL." : ""));
        if (!McpRevision.IsLegacy(version) || pin == McpProtocolVersion.V2025_11_25 && version != McpRevision.Legacy)
            throw new McpConnectionException("The MCP server supports none of the protocol revisions that this scope allows.");
        var link = new McpLink(version, reply.Session);
        await transport.NotifyAsync(McpRequest.Notification("notifications/initialized"), link, cancellation).ConfigureAwait(false);
        return link;
    }

    /// <summary>Sends one request within the time limit of the scope.</summary>
    internal Task<JsonElement> RequestAsync(string method, JsonObject parameters, string? name, TraceContext? trace, CancellationToken cancellation) =>
        InTimeAsync(method, async token => (await SendAsync(method, parameters, name, trace, null, token).ConfigureAwait(false)).Result, cancellation);

    internal Task<JsonElement> CallToolAsync(string tool, JsonObject arguments, TraceContext? trace, CancellationToken cancellation)
    {
        return InTimeAsync("tools/call", async token =>
        {
            try { return await CallAsync().ConfigureAwait(false); }
            // The tool wants arguments in headers, or other ones than before. Only its definition says which. Nothing ran yet.
            catch (McpRequestException error) when (error.Code == McpCode.HeaderMismatch && transport.IsModern)
            {
                await ListPagesAsync("tools/list", "tools", trace, token).ConfigureAwait(false);
                return await CallAsync().ConfigureAwait(false);
            }

            async Task<JsonElement> CallAsync()
            {
                IReadOnlyList<MirroredArgument>? mirrored;
                lock (_mirrored)
                {
                    if (InvalidTools.Contains(tool))
                        throw new McpConnectionException($"The MCP server describes the tool '{McpPolicy.Printable(tool)}' with invalid rules for HTTP headers. " +
                            "The specification forbids its use, so it did not run. The operator of the server must correct it.");
                    _mirrored.TryGetValue(tool, out mirrored);
                }
                return (await SendAsync("tools/call", new() { ["name"] = tool, ["arguments"] = arguments.DeepClone() }, tool, trace,
                    mirrored == null ? null : HttpHeaders.Values(mirrored, arguments), token).ConfigureAwait(false)).Result;
            }
        }, cancellation);
    }

    /// <summary>All pages of a list within the time limit of the scope.</summary>
    internal Task<IReadOnlyList<JsonElement>> ListAsync(string method, string property, TraceContext? trace, CancellationToken cancellation) =>
        InTimeAsync(method, token => ListPagesAsync(method, property, trace, token), cancellation);

    private async Task<IReadOnlyList<JsonElement>> ListPagesAsync(string method, string property, TraceContext? trace, CancellationToken cancellation)
    {
        var all = new List<JsonElement>();
        string? cursor = null;
        long bytes = 0;
        for (int page = 0; page < McpLimits.Pages; page++)
        {
            var parameters = new JsonObject();
            if (cursor != null) parameters["cursor"] = cursor;
            var (result, size) = await SendAsync(method, parameters, null, trace, null, cancellation).ConfigureAwait(false);
            // Each page may be as large as a message, and all of them stay in memory.
            if ((bytes += size) > McpLimits.MessageBytes)
                throw new McpConnectionException($"The MCP server returned more than {McpLimits.MessageBytes / 1024 / 1024} MiB for {method}.");
            all.AddRange(result.Items(property) ?? throw Invalid(method));
            if (all.Count > McpLimits.Items) break;
            cursor = result.Text("nextCursor");
            if (string.IsNullOrEmpty(cursor)) return method == "tools/list" ? Mirror(all) : all;
        }
        throw new McpConnectionException($"The MCP server returned more than {McpLimits.Items} entries or {McpLimits.Pages} pages for {method}.");
    }

    // The specification asks a client to leave out a tool whose rules for headers are not valid. Stdio has no headers.
    private IReadOnlyList<JsonElement> Mirror(List<JsonElement> tools)
    {
        if (transport is not HttpTransport || !transport.IsModern) return tools;
        lock (_mirrored)
        {
            _mirrored.Clear();
            var invalid = new List<string>();
            foreach (var tool in tools)
            {
                if (tool.Text("name") is not { } name) continue;
                if (HttpHeaders.Read(tool) is { } arguments) _mirrored[name] = arguments;
                else invalid.Add(name);
            }
            InvalidTools = invalid;
            // A name that is there twice is not clear either.
            tools.RemoveAll(tool => tool.Text("name") is { } name && invalid.Contains(name));
        }
        return tools;
    }

    private async Task<T> InTimeAsync<T>(string method, Func<CancellationToken, Task<T>> work, CancellationToken cancellation)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        time.CancelAfter(timeout);
        try { return await work(time.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new McpTimeoutException($"The MCP server did not answer {method} within {Seconds(timeout)} s.");
        }
    }

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);

    private async Task<(JsonElement Result, int Size)> SendAsync(string method, JsonObject parameters, string? name, TraceContext? trace,
        IReadOnlyList<KeyValuePair<string, string>>? headers, CancellationToken cancellation)
    {
        for (bool again = false; ; again = true)
        {
            // Another branch of the workflow can replace it at any time. What this request was sent with decides about its answer.
            var link = transport.Link!;
            var request = Request(method, (JsonObject)parameters.DeepClone(), trace, link) with { Name = name, Headers = headers };
            McpReply reply;
            try { reply = await transport.SendAsync(request, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (transport.AnnouncesCancellation)
            {
                await AnnounceAsync(request.Id, link).ConfigureAwait(false);
                throw;
            }
            if (reply.SessionLost && !again)
            {
                // The server forgot the session and with it did not run the request.
                await RestartAsync(link, cancellation).ConfigureAwait(false);
                continue;
            }
            if (reply.Error is { } error)
                throw new McpRequestException($"The MCP server refused {method} with error {error.Code}{Meaning(error.Code)}.", error.Code, error.Message);
            if (reply.Result is not { } result)
                throw new McpConnectionException($"The MCP server refused {method} with HTTP status {reply.Rejected}.");
            return result.Text("resultType") switch
            {
                "complete" => (result, reply.Size),
                // An older revision does not have this property.
                null when !result.TryGetProperty("resultType", out _) => (result, reply.Size),
                "input_required" => throw new McpConnectionException($"The MCP server asks for more input before it answers {method}. " +
                    "This client works without a user and cannot give it."),
                _ => throw Invalid(method)
            };
        }
    }

    private static string Meaning(int code) => code switch
    {
        -32602 => " (invalid parameters, or the name does not exist)",
        -32002 => " (resource not found)",
        McpCode.MethodNotFound => " (method not supported)",
        McpCode.MissingCapability => " (it needs something that this client does not support)",
        _ => ""
    };

    internal static McpConnectionException Invalid(string method) => new($"The MCP server sent an invalid answer to {method}.");

    private async Task RestartAsync(McpLink lost, CancellationToken cancellation)
    {
        await _starting.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // Another branch of the workflow was faster.
            if (transport.Link != lost) return;
            transport.Link = await FinishAsync(await StartAsync(cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        }
        finally { _starting.Release(); }
    }

    private async Task AnnounceAsync(long id, McpLink link)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await transport.NotifyAsync(McpRequest.Notification("notifications/cancelled", new() { ["requestId"] = id }), link, limit.Token).ConfigureAwait(false);
        }
        // The caller does not wait for the answer any more. A server that does not read cannot change that.
        catch (Exception error) when (!ExceptionGuard.IsFatal(error)) { }
    }

    private McpRequest Request(string method, JsonObject parameters, TraceContext? trace, McpLink link)
    {
        var meta = new JsonObject();
        if (link.IsModern)
        {
            var capabilities = new JsonObject();
            if (usesClientCredentials)
                capabilities["extensions"] = new JsonObject { [Meta + "oauth-client-credentials"] = new JsonObject() };
            meta[Meta + "protocolVersion"] = McpRevision.Modern;
            meta[Meta + "clientInfo"] = ClientInfo();
            meta[Meta + "clientCapabilities"] = capabilities;
        }
        if (trace is { } context)
        {
            meta[TraceContext.TraceParentKey] = context.TraceParent;
            if (!string.IsNullOrEmpty(context.TraceState)) meta[TraceContext.TraceStateKey] = context.TraceState;
        }
        if (meta.Count > 0) parameters["_meta"] = meta;
        return new(Interlocked.Increment(ref _id), method, parameters, link);
    }

    private static JsonObject ClientInfo() => new() { ["name"] = "super-activities", ["version"] = OwnVersion };
}
