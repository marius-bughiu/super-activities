using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CreateJwt"/>.</summary>
public sealed class CreateJwtViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CreateJwtViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CreateJwt.Algorithm"/>
    public DesignProperty<JwtAlgorithm> Algorithm { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.Issuer"/>
    public DesignInArgument<string> Issuer { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.Subject"/>
    public DesignInArgument<string> Subject { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.Audience"/>
    public DesignInArgument<string> Audience { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.ClaimsJson"/>
    public DesignInArgument<string> ClaimsJson { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.LifetimeSeconds"/>
    public DesignInArgument<int> LifetimeSeconds { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.KeyId"/>
    public DesignInArgument<string> KeyId { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.PrivateKey"/>
    public DesignInArgument<SecureString> PrivateKey { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.PfxPath"/>
    public DesignInArgument<string> PfxPath { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.PfxPassword"/>
    public DesignInArgument<SecureString> PfxPassword { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.CertificateThumbprint"/>
    public DesignInArgument<string> CertificateThumbprint { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.UseMachineStore"/>
    public DesignInArgument<bool> UseMachineStore { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.Secret"/>
    public DesignInArgument<SecureString> Secret { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.SecretEncoding"/>
    public DesignProperty<SecretEncoding> SecretEncoding { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.ExposeToken"/>
    public DesignInArgument<bool> ExposeToken { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.Token"/>
    public DesignOutArgument<SecureString> Token { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.ExpiresAt"/>
    public DesignOutArgument<DateTimeOffset> ExpiresAt { get; set; } = new();

    /// <inheritdoc cref="CreateJwt.PlainTextToken"/>
    public DesignOutArgument<string> PlainTextToken { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(Algorithm, 1, "Algorithm", CreateJwt.AlgorithmDescription, principal: true);
        HttpDesigner.Dropdown(Algorithm);
        HttpDesigner.Configure(Issuer, 2, "Issuer", CreateJwt.IssuerDescription, principal: true);
        HttpDesigner.Configure(Subject, 3, "Subject", CreateJwt.SubjectDescription, principal: true);
        HttpDesigner.Configure(Audience, 4, "Audience", CreateJwt.AudienceDescription, principal: true);
        HttpDesigner.Configure(ClaimsJson, 5, "Additional claims", CreateJwt.ClaimsJsonDescription);
        HttpDesigner.Configure(LifetimeSeconds, 6, "Lifetime in seconds", CreateJwt.LifetimeSecondsDescription);
        HttpDesigner.Configure(KeyId, 7, "Key ID", CreateJwt.KeyIdDescription);
        HttpDesigner.Configure(PrivateKey, 8, "Private key", CreateJwt.PrivateKeyDescription);
        HttpDesigner.Configure(PfxPath, 9, "Certificate file", CreateJwt.PfxPathDescription);
        HttpDesigner.Configure(PfxPassword, 10, "Certificate password", CreateJwt.PfxPasswordDescription);
        HttpDesigner.Configure(CertificateThumbprint, 11, "Certificate thumbprint", CreateJwt.CertificateThumbprintDescription);
        HttpDesigner.Configure(UseMachineStore, 12, "Use machine store", CreateJwt.UseMachineStoreDescription);
        HttpDesigner.Configure(Secret, 13, "Shared secret", CreateJwt.SecretDescription);
        HttpDesigner.Configure(SecretEncoding, 14, "Shared secret encoding", CreateJwt.SecretEncodingDescription);
        HttpDesigner.Dropdown(SecretEncoding);
        HttpDesigner.Configure(ExposeToken, 15, "Allow plain text output", CreateJwt.ExposeTokenDescription);
        HttpDesigner.Configure(Token, 16, "Token", CreateJwt.TokenDescription, principal: true);
        HttpDesigner.Configure(ExpiresAt, 17, "Expires at", CreateJwt.ExpiresAtDescription);
        HttpDesigner.Configure(PlainTextToken, 18, "Plain text token", CreateJwt.PlainTextTokenDescription);
    }
}
