using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Super.Extensions;
using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>Streamable HTTP: one POST for each message. The answer is JSON or a stream of events that ends with it.</summary>
internal sealed class HttpTransport : McpTransport
{
    private const string SessionHeader = "Mcp-Session-Id";
    private readonly HttpClient _client;
    private readonly Uri _url;
    private readonly IReadOnlyList<KeyValuePair<string, string>> _headers;
    private readonly ClientCredentials? _credentials;

    /// <param name="http">The transport that the project uses for all outbound requests.</param>
    /// <param name="url">Address of the server.</param>
    /// <param name="headers">Extra headers, checked by <see cref="HttpHeaders.Check"/>.</param>
    /// <param name="credentials">Where to get an access token, or null to send only the headers.</param>
    internal HttpTransport(OutboundHttp http, Uri url, IReadOnlyList<KeyValuePair<string, string>> headers, ClientCredentials? credentials)
    {
        (_url, _headers, _credentials) = (url, headers, credentials);
        _client = http.For(url).CreateClient();
        // Every call has its own time limit, which also covers the answer. A tool may take longer than telemetry.
        _client.Timeout = Timeout.InfiniteTimeSpan;
    }

    // Closing the stream is the signal for a server of the revision 2026-07-28.
    internal override bool AnnouncesCancellation => !IsModern;

    internal override async Task<McpReply> SendAsync(McpRequest request, CancellationToken cancellation)
    {
        using var response = await PostAsync(request.Serialize(), request.Link, request, cancellation).ConfigureAwait(false);
        int status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            string? session = null;
            if (request.Method == "initialize" && response.Headers.TryGetValues(SessionHeader, out var values))
                session = values.First() is { Length: <= 1024 } id && id.All(c => c is >= '!' and <= '~')
                    ? id : throw new McpConnectionException("The MCP server sent an invalid session ID.");
            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            var reply = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() switch
            {
                "application/json" => Answer(McpMessage.TryParse(await ReadAsync(body, cancellation).ConfigureAwait(false)), request.Id),
                "text/event-stream" => await ListenAsync(body, request, cancellation).ConfigureAwait(false),
                _ => throw new McpConnectionException("The address answers, but not like an MCP server. Check the URL.")
            };
            return reply with { Session = session };
        }
        if (status is 401 or 403)
            throw new McpConnectionException($"The MCP server refused the credentials with HTTP status {status}.");
        if (status == 404 && request.Link?.Session != null) return new(Rejected: status, SessionLost: true);
        if (status is >= 400 and < 500 and not 407 and not 408 and not 429)
        {
            // A server explains a refused request in the body. Anything else in it is not worth more than the status.
            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            var error = McpMessage.TryParse(await ReadAsync(body, cancellation).ConfigureAwait(false))?.Reply?.Error;
            return new(Error: error, Rejected: status);
        }
        throw new McpConnectionException(status is >= 300 and < 400
            ? $"The MCP server redirects with HTTP status {status}. Set the URL that it redirects to."
            : $"The MCP server failed with HTTP status {status}.");
    }

    internal override async Task NotifyAsync(byte[] message, McpLink? link, CancellationToken cancellation)
    {
        using var response = await PostAsync(message, link, null, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new McpConnectionException($"The MCP server refused a notification with HTTP status {(int)response.StatusCode}.");
    }

    internal override async Task CloseAsync(bool hurry)
    {
        try
        {
            if (Link?.Session == null) return;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(hurry ? 0.5 : 2));
            using var message = await CreateAsync(HttpMethod.Delete, Link, null, limit.Token).ConfigureAwait(false);
            // A server may refuse this. It then ends the session on its own.
            using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error)) { }
        finally { _client.Dispose(); }
    }

    private async Task<HttpResponseMessage> PostAsync(byte[] body, McpLink? link, McpRequest? request, CancellationToken cancellation)
    {
        for (bool again = false; ; again = true)
        {
            using var message = await CreateAsync(HttpMethod.Post, link, request, cancellation).ConfigureAwait(false);
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            }
            // The message can contain the address of a proxy.
            catch (HttpRequestException error)
            {
                throw new McpConnectionException($"Cannot reach the MCP server at {_url.Host}. " + (error.InnerException is
                    System.Security.Authentication.AuthenticationException ? "The secure connection failed. Check the certificate settings."
                    : "Check the URL, the network and the outbound HTTP settings."));
            }
            // A server can revoke a token before it expires. It did nothing yet, so the request can go out again.
            if (response.StatusCode != HttpStatusCode.Unauthorized || _credentials == null || again) return response;
            response.Dispose();
            _credentials.Forget();
        }
    }

    private async Task<HttpRequestMessage> CreateAsync(HttpMethod method, McpLink? link, McpRequest? request, CancellationToken cancellation)
    {
        var message = new HttpRequestMessage(method, _url);
        message.Headers.Accept.Add(new("application/json"));
        message.Headers.Accept.Add(new("text/event-stream"));
        if (link != null) message.Headers.Add("MCP-Protocol-Version", link.Version);
        if (link?.Session != null) message.Headers.Add(SessionHeader, link.Session);
        if (link?.IsModern == true && request != null)
        {
            message.Headers.Add("Mcp-Method", request.Method);
            if (request.Name != null) message.Headers.Add("Mcp-Name", HttpHeaders.Encode(request.Name));
            foreach (var (name, value) in request.Headers ?? []) message.Headers.Add("Mcp-Param-" + name, HttpHeaders.Encode(value));
        }
        foreach (var (name, value) in _headers) message.Headers.TryAddWithoutValidation(name, value);
        if (_credentials != null)
            message.Headers.Authorization = new("Bearer", await _credentials.GetAsync(cancellation).ConfigureAwait(false));
        return message;
    }

    private static McpReply Answer(McpMessage? message, long id) =>
        message is { } one && one.Answers(id) && one.Reply is { } reply ? reply
            : throw new McpConnectionException("The MCP server sent an invalid answer.");

    private static async Task<byte[]> ReadAsync(Stream body, CancellationToken cancellation)
    {
        using var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (await ReadAsync(body, buffer, cancellation).ConfigureAwait(false) is > 0 and var count)
        {
            if (result.Length + count > McpLimits.MessageBytes) throw TooLarge();
            result.Write(buffer, 0, count);
        }
        return result.ToArray();
    }

    // https://html.spec.whatwg.org/multipage/server-sent-events.html
    private async Task<McpReply> ListenAsync(Stream body, McpRequest request, CancellationToken cancellation)
    {
        var lines = new LineReader(body, McpLimits.MessageBytes, anyBreak: true);
        var data = new MemoryStream();
        bool first = true;
        try
        {
            while (await lines.ReadAsync(cancellation).ConfigureAwait(false) is { } line)
            {
                // One byte order mark at the start of the stream does not belong to the first field.
                if (first && line.Span.StartsWith(Encoding.UTF8.Preamble)) line = line[Encoding.UTF8.Preamble.Length..];
                first = false;
                if (line.IsEmpty)
                {
                    // A server can open the stream with an event without data. Progress and log messages come before the answer.
                    if (data.Length > 0 && McpMessage.TryParse(data.ToArray()) is { } message)
                    {
                        if (message.Answers(request.Id)) return Answer(message, request.Id);
                        if (message.IsRequest && request.Link?.IsModern != true) await NotifyAsync(message.Refusal(), request.Link, cancellation).ConfigureAwait(false);
                    }
                    data.SetLength(0);
                    continue;
                }
                if (Field(line, "data") is not { } value) continue;
                if (data.Length + value.Length >= McpLimits.MessageBytes) throw TooLarge();
                if (data.Length > 0) data.WriteByte((byte)'\n');
                data.Write(value.Span);
            }
        }
        catch (LineTooLongException) { throw TooLarge(); }
        catch (IOException) { throw Broken(); }
        throw new McpConnectionException("The MCP server closed the connection before it answered.");
    }

    // A line starts with the name of a field. After the colon, one space does not belong to the value.
    private static ReadOnlyMemory<byte>? Field(ReadOnlyMemory<byte> line, string name)
    {
        if (!line.Span.StartsWith(Encoding.ASCII.GetBytes(name + ":"))) return null;
        var value = line[(name.Length + 1)..];
        return !value.IsEmpty && value.Span[0] == ' ' ? value[1..] : value;
    }

    private static McpConnectionException Broken() => new("The connection to the MCP server broke before it answered.");

    private static McpConnectionException TooLarge() =>
        new($"The MCP server sent a message above {McpLimits.MessageBytes / 1024 / 1024} MiB.");

    private static async ValueTask<int> ReadAsync(Stream body, Memory<byte> buffer, CancellationToken cancellation)
    {
        try { return await body.ReadAsync(buffer, cancellation).ConfigureAwait(false); }
        catch (IOException) { throw Broken(); }
    }
}
