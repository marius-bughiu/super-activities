using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetOAuthToken"/>.</summary>
public sealed class GetOAuthTokenViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetOAuthTokenViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetOAuthToken.TokenEndpoint"/>
    public DesignInArgument<string> TokenEndpoint { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.ClientId"/>
    public DesignInArgument<string> ClientId { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.Grant"/>
    public DesignProperty<OAuthGrant> Grant { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.Authentication"/>
    public DesignProperty<OAuthClientAuthentication> Authentication { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.Scopes"/>
    public DesignInArgument<string> Scopes { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.ClientSecret"/>
    public DesignInArgument<SecureString> ClientSecret { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.RefreshToken"/>
    public DesignInArgument<SecureString> RefreshToken { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.JwtAssertion"/>
    public DesignInArgument<SecureString> JwtAssertion { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.DeviceAuthorizationEndpoint"/>
    public DesignInArgument<string> DeviceAuthorizationEndpoint { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.PfxPath"/>
    public DesignInArgument<string> PfxPath { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.PfxPassword"/>
    public DesignInArgument<SecureString> PfxPassword { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.CertificateThumbprint"/>
    public DesignInArgument<string> CertificateThumbprint { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.UseMachineStore"/>
    public DesignInArgument<bool> UseMachineStore { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.KeyId"/>
    public DesignInArgument<string> KeyId { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.Audience"/>
    public DesignInArgument<string> Audience { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.SigningAlgorithm"/>
    public DesignProperty<OAuthSigningAlgorithm> SigningAlgorithm { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.UseMutualTls"/>
    public DesignInArgument<bool> UseMutualTls { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.CacheOnDisk"/>
    public DesignInArgument<bool> CacheOnDisk { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.RefreshSkewSeconds"/>
    public DesignInArgument<int> RefreshSkewSeconds { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.ExposeBearerToken"/>
    public DesignInArgument<bool> ExposeBearerToken { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.AccessToken"/>
    public DesignOutArgument<SecureString> AccessToken { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.ExpiresAt"/>
    public DesignOutArgument<DateTimeOffset> ExpiresAt { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.GrantedScopes"/>
    public DesignOutArgument<string> GrantedScopes { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.UpdatedRefreshToken"/>
    public DesignOutArgument<SecureString> UpdatedRefreshToken { get; set; } = new();

    /// <inheritdoc cref="GetOAuthToken.BearerToken"/>
    public DesignOutArgument<string> BearerToken { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(TokenEndpoint, 1, "Token endpoint", GetOAuthToken.TokenEndpointDescription, principal: true);
        HttpDesigner.Configure(ClientId, 2, "Client ID", GetOAuthToken.ClientIdDescription, principal: true);
        TokenEndpoint.IsRequired = true;
        ClientId.IsRequired = true;
        HttpDesigner.Configure(Grant, 3, "Grant", GetOAuthToken.GrantDescription, principal: true);
        HttpDesigner.Dropdown(Grant);
        HttpDesigner.Configure(Authentication, 4, "Client authentication", GetOAuthToken.AuthenticationDescription, principal: true);
        HttpDesigner.Dropdown(Authentication);
        HttpDesigner.Configure(Scopes, 5, "Scopes", GetOAuthToken.ScopesDescription, principal: true);
        HttpDesigner.Configure(ClientSecret, 6, "Client secret", GetOAuthToken.ClientSecretDescription);
        HttpDesigner.Configure(RefreshToken, 7, "Refresh token", GetOAuthToken.RefreshTokenDescription);
        HttpDesigner.Configure(JwtAssertion, 8, "JWT bearer assertion", GetOAuthToken.JwtAssertionDescription);
        HttpDesigner.Configure(DeviceAuthorizationEndpoint, 9, "Device authorization endpoint", GetOAuthToken.DeviceAuthorizationEndpointDescription);
        HttpDesigner.Configure(PfxPath, 10, "Certificate file", GetOAuthToken.PfxPathDescription);
        HttpDesigner.Configure(PfxPassword, 11, "Certificate password", GetOAuthToken.PfxPasswordDescription);
        HttpDesigner.Configure(CertificateThumbprint, 12, "Certificate thumbprint", GetOAuthToken.CertificateThumbprintDescription);
        HttpDesigner.Configure(UseMachineStore, 13, "Use machine store", GetOAuthToken.UseMachineStoreDescription);
        HttpDesigner.Configure(KeyId, 14, "Signing key ID", GetOAuthToken.KeyIdDescription);
        HttpDesigner.Configure(Audience, 15, "Assertion audience", GetOAuthToken.AudienceDescription);
        HttpDesigner.Configure(SigningAlgorithm, 16, "Signing algorithm", GetOAuthToken.SigningAlgorithmDescription);
        HttpDesigner.Dropdown(SigningAlgorithm);
        HttpDesigner.Configure(UseMutualTls, 17, "Mutual TLS", GetOAuthToken.UseMutualTlsDescription);
        HttpDesigner.Configure(CacheOnDisk, 18, "Use Windows disk cache", GetOAuthToken.CacheOnDiskDescription);
        HttpDesigner.Configure(RefreshSkewSeconds, 19, "Refresh early by seconds", GetOAuthToken.RefreshSkewSecondsDescription);
        HttpDesigner.Configure(ExposeBearerToken, 20, "Allow plain text output", GetOAuthToken.ExposeBearerTokenDescription);
        HttpDesigner.Configure(AccessToken, 21, "Access token", GetOAuthToken.AccessTokenDescription, principal: true);
        HttpDesigner.Configure(ExpiresAt, 22, "Expires at", GetOAuthToken.ExpiresAtDescription, principal: true);
        HttpDesigner.Configure(GrantedScopes, 23, "Granted scopes", GetOAuthToken.GrantedScopesDescription);
        HttpDesigner.Configure(UpdatedRefreshToken, 24, "New refresh token", GetOAuthToken.UpdatedRefreshTokenDescription);
        HttpDesigner.Configure(BearerToken, 25, "Plain text bearer token", GetOAuthToken.BearerTokenDescription);
    }
}
