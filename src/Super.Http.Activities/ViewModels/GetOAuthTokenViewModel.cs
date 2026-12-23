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

    /// <inheritdoc cref="GetOAuthToken.UseRs256"/>
    public DesignInArgument<bool> UseRs256 { get; set; } = new();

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
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Configure(TokenEndpoint, 1, "Token endpoint", GetOAuthToken.TokenEndpointDescription, principal: true);
        Configure(ClientId, 2, "Client ID", GetOAuthToken.ClientIdDescription, principal: true);
        TokenEndpoint.IsRequired = true;
        ClientId.IsRequired = true;
        Configure(Grant, 3, "Grant", GetOAuthToken.GrantDescription, principal: true);
        Grant.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Grant.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value.ToString())
            .WithData(Enum.GetValues<OAuthGrant>()));
        Configure(Authentication, 4, "Client authentication", GetOAuthToken.AuthenticationDescription, principal: true);
        Authentication.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Authentication.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value.ToString())
            .WithData(Enum.GetValues<OAuthClientAuthentication>()));
        Configure(Scopes, 5, "Scopes", GetOAuthToken.ScopesDescription, principal: true);
        Configure(ClientSecret, 6, "Client secret", GetOAuthToken.ClientSecretDescription);
        Configure(RefreshToken, 7, "Refresh token", GetOAuthToken.RefreshTokenDescription);
        Configure(JwtAssertion, 8, "JWT bearer assertion", GetOAuthToken.JwtAssertionDescription);
        Configure(DeviceAuthorizationEndpoint, 9, "Device authorization endpoint", GetOAuthToken.DeviceAuthorizationEndpointDescription);
        Configure(PfxPath, 10, "Certificate file", GetOAuthToken.PfxPathDescription);
        Configure(PfxPassword, 11, "Certificate password", GetOAuthToken.PfxPasswordDescription);
        Configure(CertificateThumbprint, 12, "Certificate thumbprint", GetOAuthToken.CertificateThumbprintDescription);
        Configure(UseMachineStore, 13, "Use machine store", GetOAuthToken.UseMachineStoreDescription);
        Configure(KeyId, 14, "Signing key ID", GetOAuthToken.KeyIdDescription);
        Configure(Audience, 15, "Assertion audience", GetOAuthToken.AudienceDescription);
        Configure(UseRs256, 16, "Use RS256", GetOAuthToken.UseRs256Description);
        Configure(UseMutualTls, 17, "Mutual TLS", GetOAuthToken.UseMutualTlsDescription);
        Configure(CacheOnDisk, 18, "Use Windows disk cache", GetOAuthToken.CacheOnDiskDescription);
        Configure(RefreshSkewSeconds, 19, "Refresh early by seconds", GetOAuthToken.RefreshSkewSecondsDescription);
        Configure(ExposeBearerToken, 20, "Allow plain text output", GetOAuthToken.ExposeBearerTokenDescription);
        Configure(AccessToken, 21, "Access token", GetOAuthToken.AccessTokenDescription, principal: true);
        Configure(ExpiresAt, 22, "Expires at", GetOAuthToken.ExpiresAtDescription, principal: true);
        Configure(GrantedScopes, 23, "Granted scopes", GetOAuthToken.GrantedScopesDescription);
        Configure(UpdatedRefreshToken, 24, "New refresh token", GetOAuthToken.UpdatedRefreshTokenDescription);
        Configure(BearerToken, 25, "Plain text bearer token", GetOAuthToken.BearerTokenDescription);
    }

    private static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
