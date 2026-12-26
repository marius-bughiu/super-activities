namespace Super.Http.Activities;

/// <summary>Signature algorithm of a JSON Web Token. There is no value for a token without a signature.</summary>
public enum JwtAlgorithm
{
    /// <summary>RSA with PSS and SHA-256. The default.</summary>
    PS256,
    /// <summary>RSA with PSS and SHA-384.</summary>
    PS384,
    /// <summary>RSA with PSS and SHA-512.</summary>
    PS512,
    /// <summary>RSA with PKCS #1 v1.5 and SHA-256.</summary>
    RS256,
    /// <summary>RSA with PKCS #1 v1.5 and SHA-384.</summary>
    RS384,
    /// <summary>RSA with PKCS #1 v1.5 and SHA-512.</summary>
    RS512,
    /// <summary>ECDSA with the curve P-256 and SHA-256.</summary>
    ES256,
    /// <summary>ECDSA with the curve P-384 and SHA-384.</summary>
    ES384,
    /// <summary>ECDSA with the curve P-521 and SHA-512.</summary>
    ES512,
    /// <summary>HMAC with SHA-256 and a shared secret of at least 32 bytes.</summary>
    HS256,
    /// <summary>HMAC with SHA-384 and a shared secret of at least 48 bytes.</summary>
    HS384,
    /// <summary>HMAC with SHA-512 and a shared secret of at least 64 bytes.</summary>
    HS512
}
