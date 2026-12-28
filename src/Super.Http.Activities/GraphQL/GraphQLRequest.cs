using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

// Only these locally authored messages may reach a workflow unchanged.
internal sealed class GraphQLInputException(string message) : ArgumentException(message);
internal sealed class GraphQLResponseException(string message) : InvalidOperationException(message);

internal sealed record GraphQLResult(string Data, bool Truncated);

/// <summary>One invocation. Only the private copy of the variables changes between pages.</summary>
internal sealed class GraphQLRequest
{
    private const int RequestLimit = 1024 * 1024, ResponseLimit = 8 * 1024 * 1024;
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    private readonly Uri _endpoint;
    private readonly JsonObject _body = new();
    private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);
    private readonly int? _timeoutMs;
    private readonly string[]? _path;
    private readonly int _maxPages, _maxItems;

    internal GraphQLRequest(string endpoint, string query, string? operationName, Dictionary<string, object>? variables,
        string? variablesJson, Dictionary<string, string>? headers, string? accessToken, int? timeoutMs,
        string? connectionPath, int maxPages, int maxItems)
    {
        try { _endpoint = OAuthEndpoint.Https(endpoint); }
        catch (OAuthFailure) { throw new GraphQLInputException("Set a trusted HTTPS endpoint without user information or a fragment."); }
        if (_endpoint.Query.Length != 0) throw new GraphQLInputException("Remove the query string from the GraphQL endpoint.");
        if (string.IsNullOrWhiteSpace(query) || query.Length > RequestLimit)
            throw new GraphQLInputException("Supply a GraphQL document of up to 1 MiB.");
        if (timeoutMs is < 1 or > 600000) throw new GraphQLInputException("Set a timeout from 1 to 600000 ms or leave it empty.");
        _timeoutMs = timeoutMs;
        _body["query"] = query;
        if (!string.IsNullOrWhiteSpace(operationName)) _body["operationName"] = operationName;

        var values = ReadVariables(variables, variablesJson);
        if (!string.IsNullOrEmpty(connectionPath))
        {
            _path = connectionPath.Split('.');
            if (!_path.All(IsFieldName))
                throw new GraphQLInputException("Use GraphQL field names or aliases separated by dots in the connection path.");
            if (maxPages is < 1 or > 100 || maxItems is < 1 or > 100000)
                throw new GraphQLInputException("Set maximum pages from 1 to 100 and maximum items from 1 to 100000.");
            (_maxPages, _maxItems) = (maxPages, maxItems);
            values ??= new JsonObject();
            if (values["after"] is { } cursor && cursor.GetValueKind() != JsonValueKind.String)
                throw new GraphQLInputException("Use a string or null for the starting cursor in the after variable.");
        }
        if (values != null) _body["variables"] = values;
        ReadHeaders(headers, accessToken);
    }

    private static bool IsFieldName(string name)
    {
        static bool IsNameStart(char c) => c is '_' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';
        return name.Length > 0 && IsNameStart(name[0]) && name.All(c => IsNameStart(c) || c is >= '0' and <= '9');
    }

    private static JsonObject? ReadVariables(Dictionary<string, object>? variables, string? json)
    {
        if (!string.IsNullOrWhiteSpace(json) && variables != null)
            throw new GraphQLInputException("Supply either Variables or Variables JSON.");
        try
        {
            if (variables != null) return JsonSerializer.SerializeToNode(variables)!.AsObject();
            if (string.IsNullOrWhiteSpace(json)) return null;
            if (json.Length <= RequestLimit && JsonNode.Parse(json, documentOptions: Strict) is JsonObject values)
                return values;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { /* Never echo JSON or serializer details. */ }
        throw new GraphQLInputException("Supply GraphQL variables as one JSON object with distinct names within the 1 MiB request limit.");
    }

    private void ReadHeaders(Dictionary<string, string>? headers, string? accessToken)
    {
        if (accessToken != null)
        {
            if (accessToken.Length is 0 or > 16384 || accessToken.Any(c => c is < '!' or > '~'))
                throw new GraphQLInputException("Supply a bearer token without a prefix or spaces.");
            _headers.Add("Authorization", "Bearer " + accessToken);
        }
        if (headers == null) return;
        foreach (var (name, value) in headers)
        {
            if (name.Length is 0 or > 128 || value is not { Length: <= 16384 } || value.Any(c => c is < ' ' or > '~') ||
                name.ToLowerInvariant() is "accept" or "host" or "connection" or "keep-alive" or "te" or "trailer" or
                    "transfer-encoding" or "upgrade" or "expect" or "accept-encoding" ||
                name.StartsWith("content-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase))
                throw new GraphQLInputException("Check for reserved HTTP headers or invalid header values.");
            if (!_headers.TryAdd(name, value))
                throw new GraphQLInputException("Remove duplicate headers. Access token already sets Authorization.");
        }
    }

    internal async Task<GraphQLResult> SendAsync(OutboundHttp http, CancellationToken cancellation)
    {
        // Use the same connection as token acquisition. Do not send a collector certificate to a workflow URL.
        using var client = http.CreateIdentityClient();
        if (_timeoutMs is { } ms) client.Timeout = TimeSpan.FromMilliseconds(ms);
        client.DefaultRequestHeaders.Accept.Add(new("application/graphql-response+json"));
        client.DefaultRequestHeaders.Accept.Add(new("application/json"));
        foreach (var (name, value) in _headers)
            if (!client.DefaultRequestHeaders.TryAddWithoutValidation(name, value))
                throw new GraphQLInputException("Invalid GraphQL request header name.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_path != null && _body["variables"]!["after"] is { } start) seen.Add(start.GetValue<string>());
        var nodes = new List<string>();
        int remaining = ResponseLimit;
        for (int page = 1; ; page++)
        {
            cancellation.ThrowIfCancellationRequested();
            var bytes = await PostAsync(client, remaining, cancellation).ConfigureAwait(false);
            remaining -= bytes.Length;
            using var document = JsonDocument.Parse(bytes, Strict);
            var data = Data(document.RootElement);
            if (_path == null) return new(data.GetRawText(), false);

            var (items, more, next) = ReadPage(data, _path);
            if (next != null && !seen.Add(next))
                throw new GraphQLResponseException("The GraphQL connection returned a repeated cursor.");

            int take = Math.Min(items.GetArrayLength(), _maxItems - nodes.Count);
            foreach (var node in items.EnumerateArray().Take(take)) nodes.Add(node.GetRawText());
            bool omitted = take < items.GetArrayLength();
            if (!more || page == _maxPages || nodes.Count == _maxItems)
                return new("[" + string.Join(",", nodes) + "]", more || omitted);

            if (next == null)
                throw new GraphQLResponseException("The GraphQL connection needs a nonempty pageInfo.endCursor to request another page.");
            _body["variables"]!["after"] = next;
        }
    }

    private static (JsonElement Nodes, bool More, string? Next) ReadPage(JsonElement connection, string[] path)
    {
        foreach (var field in path)
        {
            if (connection.ValueKind != JsonValueKind.Object || !connection.TryGetProperty(field, out var child) ||
                child.ValueKind != JsonValueKind.Object)
                throw new GraphQLResponseException("The GraphQL connection path must lead to an object under data.");
            connection = child;
        }
        if (!connection.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            throw new GraphQLResponseException("The GraphQL connection must contain a nodes array.");
        if (!connection.TryGetProperty("pageInfo", out var info) || info.ValueKind != JsonValueKind.Object)
            throw new GraphQLResponseException("The GraphQL connection must contain a pageInfo object.");
        if (!info.TryGetProperty("hasNextPage", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new GraphQLResponseException("The GraphQL connection must contain a boolean pageInfo.hasNextPage.");

        bool more = flag.GetBoolean();
        string? next = more && info.TryGetProperty("endCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
            ? cursor.GetString() : null;
        return (nodes, more, string.IsNullOrWhiteSpace(next) ? null : next);
    }

    private async Task<byte[]> PostAsync(HttpClient client, int remaining, CancellationToken cancellation)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(_body);
        if (body.Length > RequestLimit) throw new GraphQLInputException("The GraphQL request exceeds 1 MiB.");
        using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = new ByteArrayContent(body) };
        message.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        // ResponseHeadersRead ends HttpClient's timer early. Cover stalled and lengthless bodies as well.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(client.Timeout);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        for (int count; (count = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0;)
        {
            if (result.Length + count > remaining) throw new GraphQLResponseException("GraphQL responses exceed 8 MiB in total.");
            result.Write(buffer, 0, count);
        }
        return result.ToArray();
    }

    private static JsonElement Data(JsonElement root)
    {
        bool present = root.TryGetProperty("data", out var data);
        if (root.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
            throw new GraphQLException(errors.GetRawText(), present ? data.GetRawText() : null);
        if (data.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            throw new GraphQLResponseException("The GraphQL response has no valid data field.");
        return data;
    }
}
