using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>Acquires a bearer token for an HTTPS API using the registered OAuth application.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Acquires a bearer token for an HTTPS API using the registered OAuth application.")]
public sealed partial class GetOAuthToken : AsyncCodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get OAuth Token";

    /// <summary>Creates a Get OAuth Token activity.</summary>
    public GetOAuthToken() => DisplayName = DefaultDisplayName;

    internal const string TokenEndpointDescription = "Absolute HTTPS token URL from the identity provider. Use the exact registered endpoint.";

    /// <summary>Absolute HTTPS token URL from the identity provider. Use the exact registered endpoint.</summary>
    [RequiredArgument]
    [Description(TokenEndpointDescription)]
    public InArgument<string> TokenEndpoint { get; set; } = new();

    internal const string ClientIdDescription = "Public application identifier registered with the identity provider.";

    /// <summary>Public application identifier registered with the identity provider.</summary>
    [RequiredArgument]
    [Description(ClientIdDescription)]
    public InArgument<string> ClientId { get; set; } = new();

    internal const string GrantDescription = "Choose client credentials, refresh token, JWT bearer or attended device code.";

    /// <summary>Choose client credentials, refresh token, JWT bearer or attended device code.</summary>
    [Description(GrantDescription)]
    public OAuthGrant Grant { get; set; }

    internal const string AuthenticationDescription = "How the client authenticates to the token endpoint. The default is HTTP Basic.";

    /// <summary>How the client authenticates to the token endpoint. The default is HTTP Basic.</summary>
    [Description(AuthenticationDescription)]
    public OAuthClientAuthentication Authentication { get; set; }

    internal const string ScopesDescription = "Space-separated scope names. Leave empty to request the provider default.";

    /// <summary>Space-separated scope names. Leave empty to request the provider default.</summary>
    [Description(ScopesDescription)]
    public InArgument<string>? Scopes { get; set; } = new();

    internal const string ClientSecretDescription = "Secure application secret for Basic or form authentication. Retrieve it from a credential store.";

    /// <summary>Secure application secret for Basic or form authentication. Retrieve it from a credential store.</summary>
    [Description(ClientSecretDescription)]
    public InArgument<SecureString>? ClientSecret { get; set; } = new();

    internal const string RefreshTokenDescription = "Current refresh token for the refresh token grant. Save the replacement securely when supplied.";

    /// <summary>Current refresh token for the refresh token grant. Save the replacement securely when supplied.</summary>
    [Description(RefreshTokenDescription)]
    public InArgument<SecureString>? RefreshToken { get; set; } = new();

    internal const string JwtAssertionDescription = "Signed grant assertion for JWT bearer. The issuer must supply a fresh assertion as required.";

    /// <summary>Signed grant assertion for JWT bearer. The issuer must supply a fresh assertion as required.</summary>
    [Description(JwtAssertionDescription)]
    public InArgument<SecureString>? JwtAssertion { get; set; } = new();

    internal const string DeviceAuthorizationEndpointDescription = "HTTPS device code URL on the token endpoint origin. Requires an attended Windows session.";

    /// <summary>HTTPS device code URL on the token endpoint origin. Requires an attended Windows session.</summary>
    [Description(DeviceAuthorizationEndpointDescription)]
    public InArgument<string>? DeviceAuthorizationEndpoint { get; set; } = new();

    internal const string PfxPathDescription = "Absolute local path of the PFX for signing or mutual TLS. Leave blank for a Windows store certificate.";

    /// <summary>Absolute local path of the PFX for signing or mutual TLS. Leave blank for a Windows store certificate.</summary>
    [Description(PfxPathDescription)]
    public InArgument<string>? PfxPath { get; set; } = new();

    internal const string PfxPasswordDescription = "Optional secure password for the PFX file.";

    /// <summary>Optional secure password for the PFX file.</summary>
    [Description(PfxPasswordDescription)]
    public InArgument<SecureString>? PfxPassword { get; set; } = new();

    internal const string CertificateThumbprintDescription = "Thumbprint of the Windows personal certificate. Leave blank for a PFX.";

    /// <summary>Thumbprint of the Windows personal certificate. Leave blank for a PFX.</summary>
    [Description(CertificateThumbprintDescription)]
    public InArgument<string>? CertificateThumbprint { get; set; } = new();

    internal const string UseMachineStoreDescription = "Use LocalMachine instead of CurrentUser when reading the Windows certificate store.";

    /// <summary>Use LocalMachine instead of CurrentUser when reading the Windows certificate store.</summary>
    [Description(UseMachineStoreDescription)]
    public InArgument<bool>? UseMachineStore { get; set; } = new();

    internal const string KeyIdDescription = "Optional registered key identifier for the signed JWT header.";

    /// <summary>Optional registered key identifier for the signed JWT header.</summary>
    [Description(KeyIdDescription)]
    public InArgument<string>? KeyId { get; set; } = new();

    internal const string AudienceDescription = "Exact registered audience for private_key_jwt. Defaults to the token endpoint.";

    /// <summary>Exact registered audience for private_key_jwt. Defaults to the token endpoint.</summary>
    [Description(AudienceDescription)]
    public InArgument<string>? Audience { get; set; } = new();

    internal const string SigningAlgorithmDescription = "Algorithm for private_key_jwt. Defaults to PS256. Select RS256 for a provider that does not accept PS256, such as Okta.";

    /// <summary>Algorithm for private_key_jwt. Defaults to PS256. Select RS256 for a provider that does not accept PS256, such as Okta.</summary>
    [Description(SigningAlgorithmDescription)]
    public OAuthSigningAlgorithm SigningAlgorithm { get; set; }

    internal const string UseMutualTlsDescription = "Present the selected certificate during TLS negotiation with the token endpoint.";

    /// <summary>Present the selected certificate during TLS negotiation with the token endpoint.</summary>
    [Description(UseMutualTlsDescription)]
    public InArgument<bool>? UseMutualTls { get; set; } = new();

    internal const string CacheOnDiskDescription = "Also cache tokens under the local Windows user with DPAPI. Default is memory only.";

    /// <summary>Also cache tokens under the local Windows user with DPAPI. Default is memory only.</summary>
    [Description(CacheOnDiskDescription)]
    public InArgument<bool>? CacheOnDisk { get; set; } = new();

    internal const string RefreshSkewSecondsDescription = "Refresh when this many seconds remain. Defaults to 60. Use 0 to 3600.";

    /// <summary>Refresh when this many seconds remain. Defaults to 60. Use 0 to 3600.</summary>
    [Description(RefreshSkewSecondsDescription)]
    public InArgument<int>? RefreshSkewSeconds { get; set; } = new(60);

    internal const string ExposeBearerTokenDescription = "Only enable for an HTTP Request field that requires a String. Keep the workflow private.";

    /// <summary>Only enable for an HTTP Request field that requires a String. Keep the workflow private.</summary>
    [Description(ExposeBearerTokenDescription)]
    public InArgument<bool>? ExposeBearerToken { get; set; } = new();

    internal const string AccessTokenDescription = "Read-only secure bearer token. Prefer this output whenever the next activity supports it.";

    /// <summary>Read-only secure bearer token. Prefer this output whenever the next activity supports it.</summary>
    [Description(AccessTokenDescription)]
    public OutArgument<SecureString>? AccessToken { get; set; } = new();

    internal const string ExpiresAtDescription = "UTC expiration from the response lifetime and request start, or DateTimeOffset.MinValue if no lifetime was reported.";

    /// <summary>UTC expiration from the response lifetime and request start, or DateTimeOffset.MinValue if no lifetime was reported.</summary>
    [Description(ExpiresAtDescription)]
    public OutArgument<DateTimeOffset>? ExpiresAt { get; set; } = new();

    internal const string GrantedScopesDescription = "Space-separated scopes reported by the provider or the requested scopes if omitted.";

    /// <summary>Space-separated scopes reported by the provider or the requested scopes if omitted.</summary>
    [Description(GrantedScopesDescription)]
    public OutArgument<string>? GrantedScopes { get; set; } = new();

    internal const string UpdatedRefreshTokenDescription = "New refresh token, or Nothing when the provider returned none. Store any replacement securely.";

    /// <summary>New refresh token, or Nothing when the provider returned none. Store any replacement securely.</summary>
    [Description(UpdatedRefreshTokenDescription)]
    public OutArgument<SecureString>? UpdatedRefreshToken { get; set; } = new();

    internal const string BearerTokenDescription = "Access token without the Bearer prefix only when plain text output is explicitly enabled. Otherwise empty.";

    /// <summary>Access token without the Bearer prefix only when plain text output is explicitly enabled. Otherwise empty.</summary>
    [Description(BearerTokenDescription)]
    public OutArgument<string>? BearerToken { get; set; } = new();
}
