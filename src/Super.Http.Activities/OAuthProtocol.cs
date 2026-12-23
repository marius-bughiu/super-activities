using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Http.Activities;

// RFC 6749, 7523 and 8628. This client talks only to configured identity
// endpoints. Resource API calls remain in UiPath HTTP Request.
internal sealed class OAuthProtocol(HttpClient client)
{
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    internal Action<Uri, string, int> Prompt { get; init; } = DeviceAuthorization.Prompt;
    internal const int BodyLimit = 128 * 1024;

    internal async Task<OAuthResult> AcquireAsync(OAuthRequest request, X509Certificate2? certificate,
        CancellationToken cancellation)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (request.Grant == OAuthGrant.DeviceCode)
                return await DeviceAsync(request, cancellation).ConfigureAwait(false);

            var fields = new Dictionary<string, string>();
            switch (request.Grant)
            {
                case OAuthGrant.ClientCredentials:
                    fields.Add("grant_type", "client_credentials");
                    break;
                case OAuthGrant.RefreshToken:
                    fields.Add("grant_type", "refresh_token");
                    fields.Add("refresh_token", request.Refresh!);
                    break;
                case OAuthGrant.JwtBearer:
                    fields.Add("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer");
                    fields.Add("assertion", request.Assertion!);
                    break;
                default:
                    throw OAuthFailure.Invalid();
            }
            if (request.Scopes.Length != 0) fields.Add("scope", request.Scopes);
            AuthenticationHeaderValue? header = null;
            if (request.Authentication == OAuthClientAuthentication.Basic)
            {
                // Both halves are separately form-encoded before the delimiter.
                var pair = WebUtility.UrlEncode(request.Client) + ":" + WebUtility.UrlEncode(request.Secret);
                header = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(pair)));
            }
            else
            {
                fields.Add("client_id", request.Client);
                if (request.Authentication == OAuthClientAuthentication.ClientSecretPost)
                    fields.Add("client_secret", request.Secret!);
                else if (request.Authentication == OAuthClientAuthentication.PrivateKeyJwt)
                {
                    fields.Add("client_assertion_type", "urn:ietf:params:oauth:client-assertion-type:jwt-bearer");
                    fields.Add("client_assertion", OAuthCertificate.CreateAssertion(certificate!, request.Client,
                        request.Audience ?? request.Endpoint.OriginalString, request.KeyId, request.SigningAlgorithm, UtcNow()));
                }
            }

            var start = UtcNow();
            var response = await PostAsync(request.Endpoint, fields, header, cancellation).ConfigureAwait(false);
            return Token(response, request.Scopes, start);
        }
        catch (OAuthFailure) { throw; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new OAuthFailure("The OAuth request failed. Check connectivity, certificate settings and the provider response.");
        }
    }

    private async Task<OAuthResult> DeviceAsync(OAuthRequest request, CancellationToken cancellation)
    {
        var fields = new Dictionary<string, string> { ["client_id"] = request.Client };
        if (request.Scopes.Length != 0) fields.Add("scope", request.Scopes);
        var start = UtcNow();
        var challenge = await PostAsync(OAuthRequest.Https(request.DeviceUrl), fields, null, cancellation).ConfigureAwait(false);
        if (challenge.Error != null) throw OAuthFailure.Provider(challenge.Error);
        var body = challenge.Body;
        string device = Required(body, "device_code");
        string code = Required(body, "user_code");
        var url = OAuthRequest.Https(Required(body, "verification_uri"));
        if (code.Length > 128 || code.Any(c => c is < ' ' or > '~') ||
            url.OriginalString.Any(c => c is < '!' or > '~')) throw OAuthFailure.Response();
        var expires = start.AddSeconds(Seconds(body, "expires_in"));
        int interval = body.TryGetProperty("interval", out _) ? Seconds(body, "interval") : 5;
        var promptedAt = UtcNow();
        int remaining = (int)(expires - promptedAt).TotalSeconds;
        if (remaining <= 0) throw OAuthFailure.Provider("expired_token");
        cancellation.ThrowIfCancellationRequested();
        Prompt(url, code, Math.Min(remaining, 300));
        // The user signs in before dismissing the dialog. That time counts
        // toward only the first poll interval.
        var promptTime = UtcNow() - promptedAt;
        fields.Remove("scope");
        fields.Add("grant_type", "urn:ietf:params:oauth:grant-type:device_code");
        fields.Add("device_code", device);

        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var wait = TimeSpan.FromSeconds(interval);
            if (promptTime > TimeSpan.Zero) wait -= promptTime;
            promptTime = TimeSpan.Zero;
            if (wait >= expires - UtcNow()) throw OAuthFailure.Provider("expired_token");
            if (wait > TimeSpan.Zero) await Delay(wait, cancellation).ConfigureAwait(false);
            start = UtcNow();
            if (start >= expires) throw OAuthFailure.Provider("expired_token");
            Reply response;
            try { response = await PostAsync(request.Endpoint, fields, null, cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                interval = checked(interval * 2);
                continue;
            }
            if (response.Error == "authorization_pending") continue;
            if (response.Error == "slow_down")
            {
                interval = checked(interval + 5);
                continue;
            }
            return Token(response, request.Scopes, start);
        }
    }

    private OAuthResult Token(Reply response, string requestedScopes, DateTimeOffset start)
    {
        if (response.Error != null) throw OAuthFailure.Provider(response.Error);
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
        if (expires <= UtcNow() || !OAuthRequest.ValidScopes(scopes) || token.Any(c => c is < '!' or > '~'))
            throw OAuthFailure.Response();
        return new(token, expires, scopes, refresh);
    }

    private static int Seconds(JsonElement body, string field)
    {
        if (body.TryGetProperty(field, out var item) &&
            (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int seconds) ||
             item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), NumberStyles.None,
                 CultureInfo.InvariantCulture, out seconds)) && seconds is > 0 and <= 31_536_000) return seconds;
        throw OAuthFailure.Response();
    }

    private static string Required(JsonElement body, string field)
    {
        if (body.TryGetProperty(field, out var item) && item.GetString() is { Length: > 0 and <= 16384 } text &&
            !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl)) return text;
        throw OAuthFailure.Response();
    }

    private sealed class Reply(JsonElement body, string? error)
    {
        internal JsonElement Body { get; } = body;
        internal string? Error { get; } = error;
    }

    private async Task<Reply> PostAsync(Uri endpoint, Dictionary<string, string> fields,
        AuthenticationHeaderValue? header, CancellationToken cancellation)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(fields) };
        message.Headers.Authorization = header;
        message.Headers.Accept.Add(new("application/json"));
        // Keep the timeout active while reading the body. The client is
        // dedicated to this grant, even when its underlying pool is shared.
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellation)
            .ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > BodyLimit) throw OAuthFailure.Response();
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        if (bytes.Length > BodyLimit) throw OAuthFailure.Response();
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var body = document.RootElement;
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Any(p => !names.Add(p.Name)))
            throw OAuthFailure.Response();
        if (response.StatusCode == HttpStatusCode.OK && !body.TryGetProperty("error", out _))
            return new(body.Clone(), null);
        // RFC 6749 uses 400 and 401. Some providers send device replies as 403 or 429.
        if ((int)response.StatusCode is >= 400 and < 500 && body.TryGetProperty("error", out var error) &&
            error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 } code)
            return new(default, code);
        throw OAuthFailure.Provider(null);
    }
}
