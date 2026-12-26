using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Creates a signed JSON Web Token for an API that trusts your key.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Creates a signed JSON Web Token for an API that trusts your key.")]
public sealed partial class CreateJwt : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Create JWT";

    /// <summary>Creates a Create JWT activity.</summary>
    public CreateJwt() => DisplayName = DefaultDisplayName;

    internal const string AlgorithmDescription = "Signature algorithm. Defaults to PS256. PS and RS need an RSA key, ES an EC key and HS a shared secret.";

    /// <summary>Signature algorithm. Defaults to PS256. PS and RS need an RSA key, ES an EC key and HS a shared secret.</summary>
    [Description(AlgorithmDescription)]
    public JwtAlgorithm Algorithm { get; set; }

    internal const string IssuerDescription = "Value of the iss claim, such as the client ID that the API knows.";

    /// <summary>Value of the iss claim, such as the client ID that the API knows.</summary>
    [Description(IssuerDescription)]
    public InArgument<string>? Issuer { get; set; } = new();

    internal const string SubjectDescription = "Value of the sub claim.";

    /// <summary>Value of the sub claim.</summary>
    [Description(SubjectDescription)]
    public InArgument<string>? Subject { get; set; } = new();

    internal const string AudienceDescription = "Value of the aud claim, such as the address of the API.";

    /// <summary>Value of the aud claim, such as the address of the API.</summary>
    [Description(AudienceDescription)]
    public InArgument<string>? Audience { get; set; } = new();

    internal const string ClaimsJsonDescription = "More claims as one JSON object. Personal data in it is readable by everyone who gets the token.";

    /// <summary>More claims as one JSON object. Personal data in it is readable by everyone who gets the token.</summary>
    [Description(ClaimsJsonDescription)]
    public InArgument<string>? ClaimsJson { get; set; } = new();

    internal const string LifetimeSecondsDescription = "Seconds until the token expires. Defaults to 300. Use 1 to 86400.";

    /// <summary>Seconds until the token expires. Defaults to 300. Use 1 to 86400.</summary>
    [Description(LifetimeSecondsDescription)]
    public InArgument<int>? LifetimeSeconds { get; set; } = new(300);

    internal const string KeyIdDescription = "Optional value of the kid header, which tells the receiver the key.";

    /// <summary>Optional value of the kid header, which tells the receiver the key.</summary>
    [Description(KeyIdDescription)]
    public InArgument<string>? KeyId { get; set; } = new();

    internal const string PrivateKeyDescription = "RSA or EC private key as PEM text without a password. Retrieve it from a credential store.";

    /// <summary>RSA or EC private key as PEM text without a password. Retrieve it from a credential store.</summary>
    [Description(PrivateKeyDescription)]
    public InArgument<SecureString>? PrivateKey { get; set; } = new();

    internal const string PfxPathDescription = "Absolute local path of a PFX file with the private key.";

    /// <summary>Absolute local path of a PFX file with the private key.</summary>
    [Description(PfxPathDescription)]
    public InArgument<string>? PfxPath { get; set; } = new();

    internal const string PfxPasswordDescription = "Optional secure password for the PFX file.";

    /// <summary>Optional secure password for the PFX file.</summary>
    [Description(PfxPasswordDescription)]
    public InArgument<SecureString>? PfxPassword { get; set; } = new();

    internal const string CertificateThumbprintDescription = "Thumbprint of a personal certificate in the Windows certificate store.";

    /// <summary>Thumbprint of a personal certificate in the Windows certificate store.</summary>
    [Description(CertificateThumbprintDescription)]
    public InArgument<string>? CertificateThumbprint { get; set; } = new();

    internal const string UseMachineStoreDescription = "Use LocalMachine instead of CurrentUser when reading the Windows certificate store.";

    /// <summary>Use LocalMachine instead of CurrentUser when reading the Windows certificate store.</summary>
    [Description(UseMachineStoreDescription)]
    public InArgument<bool>? UseMachineStore { get; set; } = new();

    internal const string SecretDescription = "Shared secret for an HS algorithm. HS256 needs at least 32 bytes, HS384 48 and HS512 64.";

    /// <summary>Shared secret for an HS algorithm. HS256 needs at least 32 bytes, HS384 48 and HS512 64.</summary>
    [Description(SecretDescription)]
    public InArgument<SecureString>? Secret { get; set; } = new();

    internal const string SecretEncodingDescription = "How the text of the shared secret stands for its bytes. Defaults to the UTF-8 bytes of the text.";

    /// <summary>How the text of the shared secret stands for its bytes. Defaults to the UTF-8 bytes of the text.</summary>
    [Description(SecretEncodingDescription)]
    public SecretEncoding SecretEncoding { get; set; }

    internal const string ExposeTokenDescription = "Only enable for a field that requires a String. Keep the workflow private.";

    /// <summary>Only enable for a field that requires a String. Keep the workflow private.</summary>
    [Description(ExposeTokenDescription)]
    public InArgument<bool>? ExposeToken { get; set; } = new();

    internal const string TokenDescription = "Read-only secure token. Prefer this output whenever the next activity supports it.";

    /// <summary>Read-only secure token. Prefer this output whenever the next activity supports it.</summary>
    [Description(TokenDescription)]
    public OutArgument<SecureString>? Token { get; set; } = new();

    internal const string ExpiresAtDescription = "UTC time at which the token expires.";

    /// <summary>UTC time at which the token expires.</summary>
    [Description(ExpiresAtDescription)]
    public OutArgument<DateTimeOffset>? ExpiresAt { get; set; } = new();

    internal const string PlainTextTokenDescription = "The token without the Bearer prefix only when plain text output is explicitly enabled. Otherwise empty.";

    /// <summary>The token without the Bearer prefix only when plain text output is explicitly enabled. Otherwise empty.</summary>
    [Description(PlainTextTokenDescription)]
    public OutArgument<string>? PlainTextToken { get; set; } = new();
}
