namespace Super.Http.Activities;

// Never use records for credentials. Their generated ToString includes field values.
internal sealed class OAuthResult(string accessToken, DateTimeOffset expiresAt, string scopes, string? refreshToken)
{
    internal string AccessToken { get; } = accessToken;
    internal DateTimeOffset ExpiresAt { get; } = expiresAt;
    internal string Scopes { get; } = scopes;
    internal string? RefreshToken { get; } = refreshToken;
}

// Only fixed messages cross the workflow boundary. Never propagate response
// descriptions, request bodies, request URIs or provider exceptions.
internal sealed class OAuthFailure(string message) : InvalidOperationException(message)
{
    internal static OAuthFailure Invalid() => new("Check the OAuth endpoint, grant and client authentication inputs.");
    internal static OAuthFailure Response() => new("The identity provider returned an invalid OAuth response.");
    internal static OAuthFailure Caching() => new("Cannot use the OAuth token cache. Check the Windows account and cache settings.");
    internal static OAuthFailure Attended() => new("Device authorization requires a local attended Windows Robot session.");
    internal static OAuthFailure Provider(string? code) => new(code switch
    {
        "invalid_client" => "OAuth invalid_client. Check the client credentials and authentication method.",
        "invalid_grant" => "OAuth invalid_grant. Check the authorization grant and clock.",
        "invalid_scope" => "OAuth invalid_scope. Check the requested scopes.",
        "unauthorized_client" => "OAuth unauthorized_client. Check the permitted grants.",
        "access_denied" or "authorization_declined" => "OAuth access_denied. The user declined authorization.",
        "expired_token" => "OAuth expired_token. Request a new device code.",
        _ => "The identity provider rejected the OAuth request."
    });
}
