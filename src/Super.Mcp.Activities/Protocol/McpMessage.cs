using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Mcp.Activities;

/// <summary>Limits for everything that a server sends. It is not trusted, whatever it says about itself.</summary>
internal static class McpLimits
{
    /// <summary>Bytes of one message, and of all pages of a list. A server sends images and files as text inside it.</summary>
    internal const int MessageBytes = 16 * 1024 * 1024;
    internal const int Depth = 64;
    /// <summary>Pages and entries of one list.</summary>
    internal const int Pages = 100, Items = 5_000;
    internal const int ErrorText = 2_000;
}

/// <summary>Protocol revisions that this client speaks. docs/mcp-client.md says what was tested.</summary>
internal static class McpRevision
{
    internal const string Modern = "2026-07-28", Legacy = "2025-11-25", Older = "2025-06-18";

    internal static bool IsLegacy(string? version) => version is Legacy or Older;
}

/// <summary>Codes of JSON-RPC and MCP that this client reacts to.</summary>
internal static class McpCode
{
    internal const int MethodNotFound = -32601, HeaderMismatch = -32020, MissingCapability = -32021, UnsupportedVersion = -32022;

    /// <summary>Only a server of the revision 2026-07-28 sends these.</summary>
    internal static bool IsModern(int code) => code is HeaderMismatch or MissingCapability or UnsupportedVersion;
}

internal sealed record McpError(int Code, string? Message, JsonElement? Data);

/// <summary>
/// One JSON-RPC request. Streamable HTTP repeats the name of its tool, prompt or resource in a header, and the arguments
/// for which the definition of the tool asks. The link is the revision and session that this request belongs to, and null
/// before there is one.
/// </summary>
internal sealed record McpRequest(long Id, string Method, JsonObject Parameters, McpLink? Link, string? Name = null,
    IReadOnlyList<KeyValuePair<string, string>>? Headers = null)
{
    internal byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(new JsonObject
    {
        ["jsonrpc"] = "2.0", ["id"] = Id, ["method"] = Method, ["params"] = Parameters
    });

    internal static byte[] Notification(string method, JsonObject? parameters = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters != null) message["params"] = parameters;
        return JsonSerializer.SerializeToUtf8Bytes(message);
    }
}

/// <summary>
/// The answer to a request, or the HTTP status of one that the server refused, with or without an error of the protocol.
/// The size is that of the message in bytes. A server over HTTP can give a session ID with the handshake.
/// </summary>
internal sealed record McpReply(JsonElement? Result = null, McpError? Error = null, int? Rejected = null, bool SessionLost = false,
    int Size = 0, string? Session = null);

/// <summary>One message from a server.</summary>
internal readonly struct McpMessage
{
    private McpMessage(JsonElement body, int size) => (Body, Size) = (body, size);

    private JsonElement Body { get; }
    private int Size { get; }

    /// <summary>The message, or null if the bytes are not a JSON object of a depth that this client accepts.</summary>
    internal static McpMessage? TryParse(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = McpLimits.Depth });
            return document.RootElement.ValueKind == JsonValueKind.Object ? new(document.RootElement.Clone(), bytes.Length) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A request of the server, which has a method and expects an answer.</summary>
    internal bool IsRequest => Body.TryGetProperty("method", out _) && Body.TryGetProperty("id", out _);

    internal bool Answers(long id) => !Body.TryGetProperty("method", out _) && Id == id;

    internal long? Id => Body.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long value) ? value : null;

    /// <summary>The result or the error. Null if the message has neither or both.</summary>
    internal McpReply? Reply
    {
        get
        {
            bool failed = Body.TryGetProperty("error", out var error);
            if (Body.TryGetProperty("result", out var result))
                return !failed && result.ValueKind == JsonValueKind.Object ? new(result, Size: Size) : null;
            if (!failed || error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("code", out var code) ||
                code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out int number)) return null;
            return new(Error: new(number, error.Text("message", McpLimits.ErrorText),
                error.TryGetProperty("data", out var data) ? data : null));
        }
    }

    /// <summary>
    /// What to answer to a request of a server before 2026-07-28. This client offers nothing that a server could ask for,
    /// such as a model or a user. It only confirms that it is there.
    /// </summary>
    internal byte[] Refusal()
    {
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(Body.GetProperty("id").GetRawText()) };
        if (Body.Text("method") == "ping") answer["result"] = new JsonObject();
        else answer["error"] = new JsonObject { ["code"] = McpCode.MethodNotFound, ["message"] = "Method not found" };
        return JsonSerializer.SerializeToUtf8Bytes(answer);
    }
}

internal static class JsonReading
{
    /// <summary>A text property, or null if it is missing or something else.</summary>
    internal static string? Text(this JsonElement body, string name, int limit = int.MaxValue)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String) return null;
        string text;
        try { text = value.GetString()!; }
        // Half a surrogate pair is no text.
        catch (InvalidOperationException) { return null; }
        return text.Length <= limit ? text : text[..limit];
    }

    /// <summary>The entries of a list. Empty if it is missing, null if it is something else.</summary>
    internal static IReadOnlyList<JsonElement>? Items(this JsonElement body, string name) =>
        !body.TryGetProperty(name, out var value) ? [] : value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : null;

    internal static string? Json(this JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetRawText() : null;
}
