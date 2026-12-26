using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;

namespace Super.Shared;

internal sealed class OAuthReply(JsonElement body, string? error, bool transient = false, TimeSpan? retryAfter = null)
{
    internal JsonElement Body { get; } = body;
    internal string? Error { get; } = error;
    internal bool Transient { get; } = transient;
    internal TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>Checked requests to an OAuth endpoint and its bearer token response, independent of the grant.</summary>
internal sealed class OAuthEndpoint(HttpClient client)
{
    internal const int BodyLimit = 128 * 1024;

    // Keep provider-specific query parameters. OAuth fields belong in the
    // POST body or Authorization header, never in the identity endpoint URL.
    private static readonly HashSet<string> OAuthFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "grant_type", "client_id", "client_secret", "client_assertion_type", "client_assertion",
        "assertion", "scope", "refresh_token", "access_token", "device_code", "user_code",
        "code", "code_verifier", "username", "password"
    };

    internal static bool HasFields(Uri endpoint)
    {
        if (endpoint.Query.Length <= 1) return false;
        foreach (string field in endpoint.Query[1..].Split('&', ';'))
            if (OAuthFields.Contains(WebUtility.UrlDecode(field.Split('=', 2)[0]))) return true;
        return false;
    }

    internal static Uri Https(string? input)
    {
        if (input is not { Length: > 0 and <= 2048 } || input.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            input.Contains('\\') || input.Contains('#') || !Uri.TryCreate(input, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.Host.Length == 0 || url.UserInfo.Length != 0 ||
            !input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || input[8..].Split('/', '?')[0].Contains('@'))
            throw OAuthFailure.Invalid();
        return url;
    }

    internal static bool ValidScopes(string value) =>
        value.Length <= 4096 && (value.Length == 0 || (value[0] != ' ' && value[^1] != ' ' && !value.Contains("  ") &&
        value.All(c => c is >= ' ' and <= '~' and not '"' and not '\\')));

    internal static string? Read(SecureString? input) => input == null ? null : new NetworkCredential("", input).Password;

    internal static AuthenticationHeaderValue Basic(string client, string secret)
    {
        // Both halves are separately form-encoded before the delimiter.
        var pair = WebUtility.UrlEncode(client) + ":" + WebUtility.UrlEncode(secret);
        return new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(pair)));
    }

    internal static OAuthResult Token(OAuthReply response, string requestedScopes, DateTimeOffset start, DateTimeOffset now)
    {
        if (response.Error != null) throw OAuthFailure.Provider(response.Error, response.Transient, response.RetryAfter);
        var body = response.Body;
        if (!Required(body, "token_type").Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            throw OAuthFailure.Response();
        string token = Required(body, "access_token");
        string? refresh = body.TryGetProperty("refresh_token", out _) ? Required(body, "refresh_token") : null;
        // An empty scope is an answer. Keycloak sends it when no client scope
        // belongs in the token. Never report the requested scopes instead.
        string scopes = requestedScopes;
        if (body.TryGetProperty("scope", out var granted))
            scopes = granted.ValueKind == JsonValueKind.String ? granted.GetString()! : throw OAuthFailure.Response();
        // RFC 6749 section 5.1 recommends expires_in but does not require it.
        DateTimeOffset? expires = body.TryGetProperty("expires_in", out _)
            ? start.AddSeconds(Seconds(body, "expires_in")) : null;
        // Some providers use characters outside the RFC 6750 grammar, such as '!'.
        // Any visible ASCII without spaces is safe in an Authorization header.
        if (expires <= now || !ValidScopes(scopes) || token.Any(c => c is < '!' or > '~'))
            throw OAuthFailure.Response();
        return new(token, expires, scopes, refresh);
    }

    internal static int Seconds(JsonElement body, string field)
    {
        if (body.TryGetProperty(field, out var item) &&
            (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int seconds) ||
             item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), NumberStyles.None,
                 CultureInfo.InvariantCulture, out seconds)) && seconds is > 0 and <= 31_536_000) return seconds;
        throw OAuthFailure.Response();
    }

    internal static string Required(JsonElement body, string field)
    {
        if (body.TryGetProperty(field, out var item) && item.GetString() is { Length: > 0 and <= 16384 } text &&
            !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl)) return text;
        throw OAuthFailure.Response();
    }

    /// <summary>How long the server asks to wait before the next request.</summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - DateTimeOffset.UtcNow : null;

    internal async Task<OAuthReply> PostAsync(Uri endpoint, Dictionary<string, string> fields,
        AuthenticationHeaderValue? header, CancellationToken cancellation)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(fields) };
        message.Headers.Authorization = header;
        message.Headers.Accept.Add(new("application/json"));
        // The timeout of the client ends with the headers here, so this one covers the body too.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(client.Timeout);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation)
            .ConfigureAwait(false);
        bool transient = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
        var retryAfter = RetryAfter(response);
        // A busy provider or the proxy in front of it can answer with anything. The status then says more than the body.
        OAuthFailure Unreadable() => transient ? OAuthFailure.Provider(null, transient, retryAfter) : OAuthFailure.Response();
        if (response.Content.Headers.ContentLength > BodyLimit) throw Unreadable();
        // A body without a length can go on forever.
        var bytes = new byte[BodyLimit + 1];
        int length = 0;
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            for (int count; length < bytes.Length &&
                 (count = await stream.ReadAsync(bytes.AsMemory(length), limit.Token).ConfigureAwait(false)) > 0;) length += count;
        }
        catch (IOException ex) { throw new HttpRequestException("The answer of the identity endpoint is incomplete.", ex); }
        if (length > BodyLimit) throw Unreadable();
        JsonDocument parsed;
        try { parsed = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException) when (transient) { throw Unreadable(); }
        using var document = parsed;
        var body = document.RootElement;
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Any(p => !names.Add(p.Name)))
            throw Unreadable();
        if (response.StatusCode == HttpStatusCode.OK && !body.TryGetProperty("error", out _))
            return new(body.Clone(), null);
        // RFC 6749 uses 400 and 401. Some providers send device replies as 403 or 429.
        if ((int)response.StatusCode is >= 400 and < 500 && body.TryGetProperty("error", out var error) &&
            error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 } code)
            return new(default, code, transient, retryAfter);
        throw OAuthFailure.Provider(null, transient, retryAfter);
    }
}
