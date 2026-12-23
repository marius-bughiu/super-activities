namespace Super.Http.Activities;

/// <summary>OAuth 2.0 authorization grant used to obtain a bearer token.</summary>
public enum OAuthGrant
{
    /// <summary>Act as the registered client.</summary>
    ClientCredentials,
    /// <summary>Exchange a previously issued refresh token.</summary>
    RefreshToken,
    /// <summary>Exchange an assertion signed by a trusted issuer.</summary>
    JwtBearer,
    /// <summary>Ask the user in an attended session to authorize a device.</summary>
    DeviceCode
}

/// <summary>OAuth client authentication at the token endpoint, independent of the grant.</summary>
public enum OAuthClientAuthentication
{
    /// <summary>Form-encoded client ID and secret in the Basic header.</summary>
    Basic,
    /// <summary>Client ID and secret in form fields.</summary>
    ClientSecretPost,
    /// <summary>Sign a short-lived client assertion with an RSA certificate.</summary>
    PrivateKeyJwt,
    /// <summary>Send only the public client ID. Also used for certificate-only mutual TLS.</summary>
    None
}

/// <summary>RSA signature algorithm for a private_key_jwt client assertion.</summary>
public enum OAuthSigningAlgorithm
{
    /// <summary>RSASSA-PSS with SHA-256.</summary>
    PS256,
    /// <summary>RSASSA-PKCS1-v1_5 with SHA-256.</summary>
    RS256
}
