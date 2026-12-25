using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

// RFC 6749, 7523 and 8628. This client talks only to configured identity
// endpoints. Resource API calls remain in UiPath HTTP Request.
internal sealed class OAuthProtocol(HttpClient client)
{
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    internal Action<Uri, string, int> Prompt { get; init; } = DeviceAuthorization.Prompt;
    private readonly OAuthEndpoint _endpoint = new(client);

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
                header = OAuthEndpoint.Basic(request.Client, request.Secret!);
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
            var response = await _endpoint.PostAsync(request.Endpoint, fields, header, cancellation).ConfigureAwait(false);
            return OAuthEndpoint.Token(response, request.Scopes, start, UtcNow());
        }
        catch (OAuthFailure) { throw; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new OAuthFailure("The OAuth request failed. Check connectivity, certificate settings and the provider response.",
                transient: ex is HttpRequestException or IOException or OperationCanceledException);
        }
    }

    private async Task<OAuthResult> DeviceAsync(OAuthRequest request, CancellationToken cancellation)
    {
        var fields = new Dictionary<string, string> { ["client_id"] = request.Client };
        if (request.Scopes.Length != 0) fields.Add("scope", request.Scopes);
        var start = UtcNow();
        var challenge = await _endpoint.PostAsync(OAuthEndpoint.Https(request.DeviceUrl), fields, null, cancellation).ConfigureAwait(false);
        if (challenge.Error != null) throw OAuthFailure.Provider(challenge.Error);
        var body = challenge.Body;
        string device = OAuthEndpoint.Required(body, "device_code");
        string code = OAuthEndpoint.Required(body, "user_code");
        var url = OAuthEndpoint.Https(OAuthEndpoint.Required(body, "verification_uri"));
        if (code.Length > 128 || code.Any(c => c is < ' ' or > '~') ||
            url.OriginalString.Any(c => c is < '!' or > '~')) throw OAuthFailure.Response();
        var expires = start.AddSeconds(OAuthEndpoint.Seconds(body, "expires_in"));
        int interval = body.TryGetProperty("interval", out _) ? OAuthEndpoint.Seconds(body, "interval") : 5;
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
            OAuthReply response;
            try { response = await _endpoint.PostAsync(request.Endpoint, fields, null, cancellation).ConfigureAwait(false); }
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
            return OAuthEndpoint.Token(response, request.Scopes, start, UtcNow());
        }
    }
}
