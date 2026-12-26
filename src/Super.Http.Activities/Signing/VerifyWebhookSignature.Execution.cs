using System.Activities;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class VerifyWebhookSignature
{
    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    private WebhookVerifier Format(ActivityContext context)
    {
        string? header = SignatureHeader?.Get(context), prefix = SignaturePrefix?.Get(context),
            time = TimestampHeader?.Get(context), content = SignedContent?.Get(context);
        if (Preset == WebhookPreset.Custom)
            return WebhookVerifier.Custom(header, prefix, SignatureEncoding, Hash, time, content, SecretEncoding);
        // A value without an effect would hide a mistake.
        if (new[] { header, prefix, time, content }.Any(text => !string.IsNullOrEmpty(text)) || SignatureEncoding != default ||
            Hash != default || SecretEncoding != default)
            throw new SignatureSettingsException("Choose the sender Custom, or leave out the properties of a custom format.");
        return WebhookVerifier.For(Preset);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var format = Format(context);
        int tolerance = SigningInput.Seconds(ToleranceSeconds?.Get(context), 300, 1, 86400, "The replay window");
        byte[] body = SigningInput.Body(BodyBytes?.Get(context), BodyText?.Get(context)) ??
            throw new SignatureSettingsException("Set the body of the request as bytes or as text.");
        string? previous = OAuthEndpoint.Read(PreviousSecret?.Get(context));
        byte[] secret = format.Secret(OAuthEndpoint.Read(Secret.Get(context)));
        byte[][] secrets = string.IsNullOrEmpty(previous) ? [secret] : [secret, format.Secret(previous)];
        SignatureRejectedException? problem = null;
        try { format.Check(Headers.Get(context), body, secrets, tolerance, DateTimeOffset.UtcNow); }
        catch (SignatureRejectedException ex) { problem = ex; }
        IsValid?.Set(context, problem == null);
        FailureReason?.Set(context, problem?.Message ?? "");
        if (problem != null && (ThrowOnInvalid?.Expression == null || ThrowOnInvalid.Get(context))) throw problem;
    }
}
