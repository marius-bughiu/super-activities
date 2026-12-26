using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="VerifyWebhookSignature"/>.</summary>
public sealed class VerifyWebhookSignatureViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public VerifyWebhookSignatureViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="VerifyWebhookSignature.Preset"/>
    public DesignProperty<WebhookPreset> Preset { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.Headers"/>
    public DesignInArgument<Dictionary<string, string>> Headers { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.BodyText"/>
    public DesignInArgument<string> BodyText { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.BodyBytes"/>
    public DesignInArgument<byte[]> BodyBytes { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.Secret"/>
    public DesignInArgument<SecureString> Secret { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.PreviousSecret"/>
    public DesignInArgument<SecureString> PreviousSecret { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.ToleranceSeconds"/>
    public DesignInArgument<int> ToleranceSeconds { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.SignatureHeader"/>
    public DesignInArgument<string> SignatureHeader { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.SignaturePrefix"/>
    public DesignInArgument<string> SignaturePrefix { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.SignatureEncoding"/>
    public DesignProperty<WebhookSignatureEncoding> SignatureEncoding { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.Hash"/>
    public DesignProperty<WebhookHash> Hash { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.TimestampHeader"/>
    public DesignInArgument<string> TimestampHeader { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.SignedContent"/>
    public DesignInArgument<string> SignedContent { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.SecretEncoding"/>
    public DesignProperty<SecretEncoding> SecretEncoding { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();

    /// <inheritdoc cref="VerifyWebhookSignature.FailureReason"/>
    public DesignOutArgument<string> FailureReason { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(Preset, 1, "Sender", VerifyWebhookSignature.PresetDescription, principal: true);
        HttpDesigner.Dropdown(Preset);
        HttpDesigner.Configure(Headers, 2, "Headers", VerifyWebhookSignature.HeadersDescription, principal: true);
        Headers.IsRequired = true;
        HttpDesigner.Configure(BodyText, 3, "Body text", VerifyWebhookSignature.BodyTextDescription, principal: true);
        HttpDesigner.Configure(BodyBytes, 4, "Body bytes", VerifyWebhookSignature.BodyBytesDescription, principal: true);
        HttpDesigner.Configure(Secret, 5, "Secret", VerifyWebhookSignature.SecretDescription, principal: true);
        Secret.IsRequired = true;
        HttpDesigner.Configure(PreviousSecret, 6, "Previous secret", VerifyWebhookSignature.PreviousSecretDescription);
        HttpDesigner.Configure(ToleranceSeconds, 7, "Replay window in seconds", VerifyWebhookSignature.ToleranceSecondsDescription);
        HttpDesigner.Configure(SignatureHeader, 8, "Signature header", VerifyWebhookSignature.SignatureHeaderDescription);
        HttpDesigner.Configure(SignaturePrefix, 9, "Signature prefix", VerifyWebhookSignature.SignaturePrefixDescription);
        HttpDesigner.Configure(SignatureEncoding, 10, "Signature encoding", VerifyWebhookSignature.SignatureEncodingDescription);
        HttpDesigner.Dropdown(SignatureEncoding);
        HttpDesigner.Configure(Hash, 11, "Hash", VerifyWebhookSignature.HashDescription);
        HttpDesigner.Dropdown(Hash);
        HttpDesigner.Configure(TimestampHeader, 12, "Timestamp header", VerifyWebhookSignature.TimestampHeaderDescription);
        HttpDesigner.Configure(SignedContent, 13, "Signed content", VerifyWebhookSignature.SignedContentDescription);
        HttpDesigner.Configure(SecretEncoding, 14, "Secret encoding", VerifyWebhookSignature.SecretEncodingDescription);
        HttpDesigner.Dropdown(SecretEncoding);
        HttpDesigner.Configure(ThrowOnInvalid, 15, "Throw on invalid", VerifyWebhookSignature.ThrowOnInvalidDescription);
        HttpDesigner.Configure(IsValid, 16, "Is valid", VerifyWebhookSignature.IsValidDescription, principal: true);
        HttpDesigner.Configure(FailureReason, 17, "Failure reason", VerifyWebhookSignature.FailureReasonDescription);
    }
}
