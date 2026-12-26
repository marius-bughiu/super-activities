using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Checks the signature, issuer, audience and lifetime of a JSON Web Token.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks the signature, issuer, audience and lifetime of a JSON Web Token.")]
public sealed partial class ValidateJwt : AsyncCodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Validate JWT";

    /// <summary>Creates a Validate JWT activity.</summary>
    public ValidateJwt() => DisplayName = DefaultDisplayName;

    internal const string TokenDescription = "The token in compact form, without the Bearer prefix.";

    /// <summary>The token in compact form, without the Bearer prefix.</summary>
    [RequiredArgument]
    [Description(TokenDescription)]
    public InArgument<string> Token { get; set; } = new();

    internal const string AllowedAlgorithmsDescription = "Algorithms that you accept, such as RS256 or RS256, ES256. The token never chooses another one.";

    /// <summary>Algorithms that you accept, such as RS256 or RS256, ES256. The token never chooses another one.</summary>
    [RequiredArgument]
    [Description(AllowedAlgorithmsDescription)]
    public InArgument<string> AllowedAlgorithms { get; set; } = new();

    internal const string IssuerDescription = "Exact iss claim that you expect.";

    /// <summary>Exact iss claim that you expect.</summary>
    [RequiredArgument]
    [Description(IssuerDescription)]
    public InArgument<string> Issuer { get; set; } = new();

    internal const string AudienceDescription = "Exact aud claim that stands for you. One of several audiences in the token is enough.";

    /// <summary>Exact aud claim that stands for you. One of several audiences in the token is enough.</summary>
    [RequiredArgument]
    [Description(AudienceDescription)]
    public InArgument<string> Audience { get; set; } = new();

    internal const string JwksUrlDescription = "HTTPS address of the public keys of the issuer. Never take it from the token.";

    /// <summary>HTTPS address of the public keys of the issuer. Never take it from the token.</summary>
    [Description(JwksUrlDescription)]
    public InArgument<string>? JwksUrl { get; set; } = new();

    internal const string PublicKeyDescription = "Public keys without a download, as PEM text or as a JSON Web Key Set.";

    /// <summary>Public keys without a download, as PEM text or as a JSON Web Key Set.</summary>
    [Description(PublicKeyDescription)]
    public InArgument<string>? PublicKey { get; set; } = new();

    internal const string SecretDescription = "Shared secret, only for HS algorithms. HS256 needs at least 32 bytes, HS384 48 and HS512 64.";

    /// <summary>Shared secret, only for HS algorithms. HS256 needs at least 32 bytes, HS384 48 and HS512 64.</summary>
    [Description(SecretDescription)]
    public InArgument<SecureString>? Secret { get; set; } = new();

    internal const string SecretEncodingDescription = "How the text of the shared secret stands for its bytes. Defaults to the UTF-8 bytes of the text.";

    /// <summary>How the text of the shared secret stands for its bytes. Defaults to the UTF-8 bytes of the text.</summary>
    [Description(SecretEncodingDescription)]
    public SecretEncoding SecretEncoding { get; set; }

    internal const string ClockToleranceSecondsDescription = "How far the clocks of the issuer and the robot can differ. Defaults to 60. Use 0 to 600.";

    /// <summary>How far the clocks of the issuer and the robot can differ. Defaults to 60. Use 0 to 600.</summary>
    [Description(ClockToleranceSecondsDescription)]
    public InArgument<int>? ClockToleranceSeconds { get; set; } = new(60);

    internal const string ThrowOnInvalidDescription = "Stop with an error if the token is not valid. Defaults to true. If you turn it off, check Is valid before you use the claims.";

    /// <summary>Stop with an error if the token is not valid. Defaults to true. If you turn it off, check Is valid before you use the claims.</summary>
    [Description(ThrowOnInvalidDescription)]
    public InArgument<bool>? ThrowOnInvalid { get; set; } = new(true);

    internal const string IsValidDescription = "True only if the signature and all claims match.";

    /// <summary>True only if the signature and all claims match.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool>? IsValid { get; set; } = new();

    internal const string FailureReasonDescription = "Why the token is not valid. Empty for a valid token. It contains no value from the token.";

    /// <summary>Why the token is not valid. Empty for a valid token. It contains no value from the token.</summary>
    [Description(FailureReasonDescription)]
    public OutArgument<string>? FailureReason { get; set; } = new();

    internal const string ClaimsJsonDescription = "Claims of a valid token as JSON. Empty for any other token.";

    /// <summary>Claims of a valid token as JSON. Empty for any other token.</summary>
    [Description(ClaimsJsonDescription)]
    public OutArgument<string>? ClaimsJson { get; set; } = new();

    internal const string HeaderJsonDescription = "Header of a valid token as JSON. Empty for any other token.";

    /// <summary>Header of a valid token as JSON. Empty for any other token.</summary>
    [Description(HeaderJsonDescription)]
    public OutArgument<string>? HeaderJson { get; set; } = new();

    internal const string ExpiresAtDescription = "UTC expiry time of a valid token, or DateTimeOffset.MinValue.";

    /// <summary>UTC expiry time of a valid token, or DateTimeOffset.MinValue.</summary>
    [Description(ExpiresAtDescription)]
    public OutArgument<DateTimeOffset>? ExpiresAt { get; set; } = new();
}
