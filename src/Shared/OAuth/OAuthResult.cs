namespace Super.Shared;

// Never use records for credentials. Their generated ToString includes field values.
// ExpiresAt is null when the provider reports no lifetime. That token is never cached.
internal sealed class OAuthResult(string accessToken, DateTimeOffset? expiresAt, string scopes, string? refreshToken)
{
    internal string AccessToken { get; } = accessToken;
    internal DateTimeOffset? ExpiresAt { get; } = expiresAt;
    internal string Scopes { get; } = scopes;
    internal string? RefreshToken { get; } = refreshToken;
}

// Only fixed messages cross the workflow boundary. Never propagate response
// descriptions, request bodies, request URIs or provider exceptions.
internal sealed class OAuthFailure(string message, bool transient = false, TimeSpan? retryAfter = null) : InvalidOperationException(message)
{
    /// <summary>Whether the same request can succeed later.</summary>
    internal bool Transient { get; } = transient;
    /// <summary>How long the provider wants to be left alone, if it says so.</summary>
    internal TimeSpan? RetryAfter { get; } = retryAfter;

    internal static OAuthFailure Invalid() => new("Check the OAuth endpoint, grant and client authentication inputs.");
    internal static OAuthFailure Outbound() => new("Cannot read the outbound HTTP settings. Check Super.Extensions.OutboundHttp and the SUPER_DISABLED switch.");
    internal static OAuthFailure Response() => new("The identity provider returned an invalid OAuth response.");
    internal static OAuthFailure Caching() => new("Cannot use the OAuth token cache. Check the Windows account and cache settings.");
    internal static OAuthFailure Attended() => new("Device authorization requires a local attended Windows Robot session.");
    internal static OAuthFailure Provider(string? code, bool transient = false, TimeSpan? retryAfter = null) => new(code switch
    {
        "invalid_client" => "OAuth invalid_client. Check the client credentials, authentication method and signing algorithm.",
        "invalid_grant" => "OAuth invalid_grant. Check the authorization grant and clock.",
        "invalid_scope" => "OAuth invalid_scope. Check the requested scopes.",
        "unauthorized_client" => "OAuth unauthorized_client. Check the permitted grants.",
        "access_denied" or "authorization_declined" => "OAuth access_denied. The user or an access policy refused the request.",
        "expired_token" => "OAuth expired_token. Request a new device code.",
        "invalid_dpop_proof" or "use_dpop_nonce" => $"OAuth {code}. The registration requires DPoP. Only bearer tokens are supported.",
        _ => "The identity provider rejected the OAuth request."
    }, transient || code == "temporarily_unavailable", retryAfter);
}
