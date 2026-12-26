using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ValidateJwt"/>.</summary>
public sealed class ValidateJwtViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateJwtViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateJwt.Token"/>
    public DesignInArgument<string> Token { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.AllowedAlgorithms"/>
    public DesignInArgument<string> AllowedAlgorithms { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.Issuer"/>
    public DesignInArgument<string> Issuer { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.Audience"/>
    public DesignInArgument<string> Audience { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.JwksUrl"/>
    public DesignInArgument<string> JwksUrl { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.PublicKey"/>
    public DesignInArgument<string> PublicKey { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.Secret"/>
    public DesignInArgument<SecureString> Secret { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.SecretEncoding"/>
    public DesignProperty<SecretEncoding> SecretEncoding { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.ClockToleranceSeconds"/>
    public DesignInArgument<int> ClockToleranceSeconds { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.FailureReason"/>
    public DesignOutArgument<string> FailureReason { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.ClaimsJson"/>
    public DesignOutArgument<string> ClaimsJson { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.HeaderJson"/>
    public DesignOutArgument<string> HeaderJson { get; set; } = new();

    /// <inheritdoc cref="ValidateJwt.ExpiresAt"/>
    public DesignOutArgument<DateTimeOffset> ExpiresAt { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(Token, 1, "Token", ValidateJwt.TokenDescription, principal: true);
        Token.IsRequired = true;
        HttpDesigner.Configure(AllowedAlgorithms, 2, "Allowed algorithms", ValidateJwt.AllowedAlgorithmsDescription, principal: true);
        AllowedAlgorithms.IsRequired = true;
        HttpDesigner.Configure(Issuer, 3, "Issuer", ValidateJwt.IssuerDescription, principal: true);
        Issuer.IsRequired = true;
        HttpDesigner.Configure(Audience, 4, "Audience", ValidateJwt.AudienceDescription, principal: true);
        Audience.IsRequired = true;
        HttpDesigner.Configure(JwksUrl, 5, "Key set URL", ValidateJwt.JwksUrlDescription, principal: true);
        HttpDesigner.Configure(PublicKey, 6, "Public key", ValidateJwt.PublicKeyDescription);
        HttpDesigner.Configure(Secret, 7, "Shared secret", ValidateJwt.SecretDescription);
        HttpDesigner.Configure(SecretEncoding, 8, "Shared secret encoding", ValidateJwt.SecretEncodingDescription);
        HttpDesigner.Dropdown(SecretEncoding);
        HttpDesigner.Configure(ClockToleranceSeconds, 9, "Clock tolerance in seconds", ValidateJwt.ClockToleranceSecondsDescription);
        HttpDesigner.Configure(ThrowOnInvalid, 10, "Throw on invalid", ValidateJwt.ThrowOnInvalidDescription);
        HttpDesigner.Configure(IsValid, 11, "Is valid", ValidateJwt.IsValidDescription, principal: true);
        HttpDesigner.Configure(FailureReason, 12, "Failure reason", ValidateJwt.FailureReasonDescription);
        HttpDesigner.Configure(ClaimsJson, 13, "Claims", ValidateJwt.ClaimsJsonDescription, principal: true);
        HttpDesigner.Configure(HeaderJson, 14, "Header", ValidateJwt.HeaderJsonDescription);
        HttpDesigner.Configure(ExpiresAt, 15, "Expires at", ValidateJwt.ExpiresAtDescription);
    }
}
