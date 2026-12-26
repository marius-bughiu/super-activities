using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Checks that a webhook comes from the sender who has the shared secret.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks that a webhook comes from the sender who has the shared secret.")]
public sealed partial class VerifyWebhookSignature : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Verify Webhook Signature";

    /// <summary>Creates a Verify Webhook Signature activity.</summary>
    public VerifyWebhookSignature() => DisplayName = DefaultDisplayName;

    internal const string PresetDescription = "Sender whose format is known. Defaults to Standard Webhooks. Choose Custom to describe another format.";

    /// <summary>Sender whose format is known. Defaults to Standard Webhooks. Choose Custom to describe another format.</summary>
    [Description(PresetDescription)]
    public WebhookPreset Preset { get; set; }

    internal const string HeadersDescription = "Headers of the received request. Upper and lower case make no difference in a name.";

    /// <summary>Headers of the received request. Upper and lower case make no difference in a name.</summary>
    [RequiredArgument]
    [Description(HeadersDescription)]
    public InArgument<Dictionary<string, string>> Headers { get; set; } = new();

    internal const string BodyTextDescription = "Exact text of the received body. Never format it or build it again from the parsed data.";

    /// <summary>Exact text of the received body. Never format it or build it again from the parsed data.</summary>
    [Description(BodyTextDescription)]
    public InArgument<string>? BodyText { get; set; } = new();

    internal const string BodyBytesDescription = "Exact bytes of the received body. Use this or the body text.";

    /// <summary>Exact bytes of the received body. Use this or the body text.</summary>
    [Description(BodyBytesDescription)]
    public InArgument<byte[]>? BodyBytes { get; set; } = new();

    internal const string SecretDescription = "Signing secret of the webhook. Retrieve it from a credential store.";

    /// <summary>Signing secret of the webhook. Retrieve it from a credential store.</summary>
    [RequiredArgument]
    [Description(SecretDescription)]
    public InArgument<SecureString> Secret { get; set; } = new();

    internal const string PreviousSecretDescription = "Old secret that is still valid while the sender changes to a new one.";

    /// <summary>Old secret that is still valid while the sender changes to a new one.</summary>
    [Description(PreviousSecretDescription)]
    public InArgument<SecureString>? PreviousSecret { get; set; } = new();

    internal const string ToleranceSecondsDescription = "How old a request can be, and how far its time can be in the future. Defaults to 300. Use 1 to 86400. GitHub and Shopify sign no time.";

    /// <summary>How old a request can be, and how far its time can be in the future. Defaults to 300. Use 1 to 86400. GitHub and Shopify sign no time.</summary>
    [Description(ToleranceSecondsDescription)]
    public InArgument<int>? ToleranceSeconds { get; set; } = new(300);

    internal const string SignatureHeaderDescription = "Only for Custom. Name of the header with the signature.";

    /// <summary>Only for Custom. Name of the header with the signature.</summary>
    [Description(SignatureHeaderDescription)]
    public InArgument<string>? SignatureHeader { get; set; } = new();

    internal const string SignaturePrefixDescription = "Only for Custom. Text before the signature in its header, such as sha256=.";

    /// <summary>Only for Custom. Text before the signature in its header, such as sha256=.</summary>
    [Description(SignaturePrefixDescription)]
    public InArgument<string>? SignaturePrefix { get; set; } = new();

    internal const string SignatureEncodingDescription = "Only for Custom. How the header writes the signature. Defaults to hexadecimal digits.";

    /// <summary>Only for Custom. How the header writes the signature. Defaults to hexadecimal digits.</summary>
    [Description(SignatureEncodingDescription)]
    public WebhookSignatureEncoding SignatureEncoding { get; set; }

    internal const string HashDescription = "Only for Custom. Hash of the HMAC. Defaults to SHA-256.";

    /// <summary>Only for Custom. Hash of the HMAC. Defaults to SHA-256.</summary>
    [Description(HashDescription)]
    public WebhookHash Hash { get; set; }

    internal const string TimestampHeaderDescription = "Only for Custom. Name of the header with the Unix time in seconds or milliseconds.";

    /// <summary>Only for Custom. Name of the header with the Unix time in seconds or milliseconds.</summary>
    [Description(TimestampHeaderDescription)]
    public InArgument<string>? TimestampHeader { get; set; } = new();

    internal const string SignedContentDescription = "Only for Custom. Text that the sender signs, with {body} and, for a timestamp header, {timestamp}. Defaults to {body}.";

    /// <summary>Only for Custom. Text that the sender signs, with {body} and, for a timestamp header, {timestamp}. Defaults to {body}.</summary>
    [Description(SignedContentDescription)]
    public InArgument<string>? SignedContent { get; set; } = new();

    internal const string SecretEncodingDescription = "Only for Custom. How the text of the secret stands for its bytes. Defaults to the UTF-8 bytes of the text.";

    /// <summary>Only for Custom. How the text of the secret stands for its bytes. Defaults to the UTF-8 bytes of the text.</summary>
    [Description(SecretEncodingDescription)]
    public SecretEncoding SecretEncoding { get; set; }

    internal const string ThrowOnInvalidDescription = "Stop with an error if the request is not valid. Defaults to true. If you turn it off, check Is valid before you use the body.";

    /// <summary>Stop with an error if the request is not valid. Defaults to true. If you turn it off, check Is valid before you use the body.</summary>
    [Description(ThrowOnInvalidDescription)]
    public InArgument<bool>? ThrowOnInvalid { get; set; } = new(true);

    internal const string IsValidDescription = "True only if a signature matches and the time is inside the replay window.";

    /// <summary>True only if a signature matches and the time is inside the replay window.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool>? IsValid { get; set; } = new();

    internal const string FailureReasonDescription = "Why the request is not valid. Empty for a valid request. It contains no value from the request.";

    /// <summary>Why the request is not valid. Empty for a valid request. It contains no value from the request.</summary>
    [Description(FailureReasonDescription)]
    public OutArgument<string>? FailureReason { get; set; } = new();
}
