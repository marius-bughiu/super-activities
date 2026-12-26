namespace Super.SecOps.Activities;

/// <summary>
/// Reasons why a certificate is not valid. A certificate can have several. New reasons can be added,
/// so test single flags instead of comparing the whole value.
/// </summary>
[Flags]
public enum CertificateProblems
{
    /// <summary>No check found a problem. Revocation is never checked.</summary>
    None = 0,
    /// <summary>The certificate has ended.</summary>
    Expired = 1,
    /// <summary>The certificate starts in the future.</summary>
    NotYetValid = 2,
    /// <summary>The certificate does not cover the name of the server.</summary>
    WrongName = 4,
    /// <summary>The certificate signed itself and the robot does not trust it.</summary>
    SelfSigned = 8,
    /// <summary>The robot does not trust the last certificate of the chain.</summary>
    UntrustedRoot = 16,
    /// <summary>An issuer is missing. The server did not send it, or the robot does not know the root.</summary>
    IncompleteChain = 32,
    /// <summary>A certificate of an issuer has ended or starts in the future.</summary>
    IssuerNotInDate = 64,
    /// <summary>A signature in the chain is wrong or uses a weak algorithm.</summary>
    BadSignature = 128,
    /// <summary>The certificate is not meant for a server, or an issuer may not issue it.</summary>
    WrongUsage = 256,
    /// <summary>Another problem that <see cref="CertificateInfo.ChainStatus"/> names.</summary>
    Other = 512
}

/// <summary>Public data of one certificate and the result of the checks. It never has a private key.</summary>
public sealed record CertificateInfo
{
    /// <summary>Where the certificate was found, such as shop.example:443 or LocalMachine\My.</summary>
    public string Source { get; init; } = "";

    /// <summary>Distinguished name of the owner.</summary>
    public string Subject { get; init; } = "";

    /// <summary>DNS names and IP addresses that the certificate covers (subject alternative names).</summary>
    public string[] Names { get; init; } = [];

    /// <summary>Distinguished name of the issuer.</summary>
    public string Issuer { get; init; } = "";

    /// <summary>Serial number in hexadecimal form.</summary>
    public string SerialNumber { get; init; } = "";

    /// <summary>Start of the validity in UTC.</summary>
    public DateTime NotBefore { get; init; }

    /// <summary>End of the validity in UTC.</summary>
    public DateTime NotAfter { get; init; }

    /// <summary>Kind of the public key, such as RSA or ECC.</summary>
    public string KeyAlgorithm { get; init; } = "";

    /// <summary>Size of an RSA or ECC key in bits. Zero for other kinds of keys and for a curve that the robot does not support.</summary>
    public int KeySize { get; init; }

    /// <summary>Algorithm of the signature, such as sha256RSA.</summary>
    public string SignatureAlgorithm { get; init; } = "";

    /// <summary>SHA-1 hash of the certificate. Windows shows it as the thumbprint.</summary>
    public string Sha1Thumbprint { get; init; } = "";

    /// <summary>SHA-256 hash of the certificate.</summary>
    public string Sha256Thumbprint { get; init; } = "";

    /// <summary>True when the store has a private key for the certificate. The key itself is never read.</summary>
    public bool HasPrivateKey { get; init; }

    /// <summary>Subjects from the certificate up to the last issuer that was found.</summary>
    public string[] Chain { get; init; } = [];

    /// <summary>Result of the chain check in the words of .NET, such as NoError or NotTimeValid, UntrustedRoot.</summary>
    public string ChainStatus { get; init; } = "";

    /// <summary>TLS version of the connection, such as Tls13. Empty for a certificate from a store.</summary>
    public string Protocol { get; init; } = "";

    /// <summary>Cipher suite of the connection. Empty for a certificate from a store.</summary>
    public string CipherSuite { get; init; } = "";

    /// <summary>Every problem that was found.</summary>
    public CertificateProblems Problems { get; init; }

    /// <summary>True when no check found a problem. Revocation is never checked.</summary>
    public bool IsValid { get; init; }
}
