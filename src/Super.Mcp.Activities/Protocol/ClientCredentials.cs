using Super.Extensions;
using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>
/// Gets access tokens for one server with the OAuth 2.0 client credentials grant, the only one of the protocol that
/// needs no user. A token is kept in memory until the scope ends or shortly before it expires.
/// </summary>
internal sealed class ClientCredentials
{
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(60);
    private readonly HttpProfile _profile;
    private readonly Uri _endpoint;
    private readonly string _client, _secret, _scopes, _resource;
    private readonly SemaphoreSlim _asking = new(1, 1);
    private OAuthResult? _token;

    internal ClientCredentials(HttpProfile profile, string endpoint, string client, string secret, string scopes, Uri server)
    {
        (_profile, _client, _secret, _scopes) = (profile, client, secret, scopes);
        _endpoint = OAuthEndpoint.Https(endpoint);
        // RFC 8707. The server can check that the token is meant for it.
        _resource = server.GetLeftPart(UriPartial.Path);
        if (OAuthEndpoint.HasFields(_endpoint) || string.IsNullOrWhiteSpace(client) || client.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsControl) || !OAuthEndpoint.ValidScopes(scopes)) throw OAuthFailure.Invalid();
    }

    internal async Task<string> GetAsync(CancellationToken cancellation)
    {
        await _asking.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_token is { } known && (known.ExpiresAt is null || known.ExpiresAt - DateTimeOffset.UtcNow > Margin)) return known.AccessToken;
            var fields = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["resource"] = _resource };
            if (_scopes.Length > 0) fields["scope"] = _scopes;
            using var client = _profile.CreateIdentityClient();
            client.MaxResponseContentBufferSize = OAuthEndpoint.BodyLimit;
            var start = DateTimeOffset.UtcNow;
            var reply = await new OAuthEndpoint(client).PostAsync(_endpoint, fields, OAuthEndpoint.Basic(_client, _secret), cancellation).ConfigureAwait(false);
            _token = OAuthEndpoint.Token(reply, _scopes, start, DateTimeOffset.UtcNow);
            return _token.AccessToken;
        }
        // Its message is fixed text of this library.
        catch (OAuthFailure error) { throw new McpConnectionException("No access token for the MCP server. " + error.Message); }
        catch (Exception error) when (error is not OperationCanceledException && !ExceptionGuard.IsFatal(error))
        {
            throw new McpConnectionException("No access token for the MCP server. Check the token endpoint and the outbound HTTP settings.");
        }
        finally { _asking.Release(); }
    }

    /// <summary>The server refused the token. The next request asks for another one.</summary>
    internal void Forget() => _token = null;
}
