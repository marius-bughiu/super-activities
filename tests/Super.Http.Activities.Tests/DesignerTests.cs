using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.Expressions;
using System.Activities.ViewModels;
using System.ComponentModel;
using System.Reflection;
using System.Security;
using System.Text.Json;
using Super.Extensions;
using Super.Http.Activities.ViewModels;
using Xunit;

namespace Super.Http.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public void DefaultsLeaveSecretsUnboundAndDiskAndPlainTextDisabled()
    {
        var activity = new GetOAuthToken();
        Assert.Equal(OAuthGrant.ClientCredentials, activity.Grant);
        Assert.Equal(OAuthClientAuthentication.Basic, activity.Authentication);
        Assert.Null(activity.ClientSecret!.Expression);
        Assert.Null(activity.RefreshToken!.Expression);
        Assert.Null(activity.JwtAssertion!.Expression);
        Assert.Null(activity.PfxPassword!.Expression);
        Assert.Null(activity.BearerToken!.Expression);
        Assert.Null(activity.ExposeBearerToken!.Expression);
        Assert.Null(activity.CacheOnDisk!.Expression);
        Assert.Null(activity.UseMachineStore!.Expression);
        Assert.Null(activity.UseMutualTls!.Expression);
        Assert.Equal(OAuthSigningAlgorithm.PS256, activity.SigningAlgorithm);
        Assert.Equal(60, Assert.IsType<Literal<int>>(activity.RefreshSkewSeconds!.Expression).Value);
        Assert.Null(new ClearTokenCache().ClearDisk!.Expression);
    }

    [Fact]
    public Task GetBindsCredentialsOptionsAndTypedResults() =>
        Verify<GetOAuthTokenViewModel>(new GetOAuthToken(), "Get OAuth Token",
            new("TokenEndpoint", "Token endpoint", Input<string>("endpoint"), Principal: true, Required: true),
            new("ClientId", "Client ID", Input<string>("client"), Principal: true, Required: true),
            new("Grant", "Grant", OAuthGrant.RefreshToken, Principal: true),
            new("Authentication", "Client authentication", OAuthClientAuthentication.PrivateKeyJwt, Principal: true),
            new("Scopes", "Scopes", Input<string>("requested"), Principal: true),
            new("ClientSecret", "Client secret", Input<SecureString>("secret")),
            new("RefreshToken", "Refresh token", Input<SecureString>("refresh")),
            new("JwtAssertion", "JWT bearer assertion", Input<SecureString>("assertion")),
            new("DeviceAuthorizationEndpoint", "Device authorization endpoint", Input<string>("deviceUrl")),
            new("PfxPath", "Certificate file", Input<string>("file")),
            new("PfxPassword", "Certificate password", Input<SecureString>("password")),
            new("CertificateThumbprint", "Certificate thumbprint", Input<string>("thumbprint")),
            new("UseMachineStore", "Use machine store", Input<bool>("machine")),
            new("KeyId", "Signing key ID", Input<string>("keyId")),
            new("Audience", "Assertion audience", Input<string>("audience")),
            new("SigningAlgorithm", "Signing algorithm", OAuthSigningAlgorithm.RS256),
            new("UseMutualTls", "Mutual TLS", Input<bool>("mutualTls")),
            new("CacheOnDisk", "Use Windows disk cache", Input<bool>("persist")),
            new("RefreshSkewSeconds", "Refresh early by seconds", Input<int>("early")),
            new("ExposeBearerToken", "Allow plain text output", Input<bool>("allowText")),
            new("AccessToken", "Access token", Output<SecureString>("token"), Principal: true),
            new("ExpiresAt", "Expires at", Output<DateTimeOffset>("expiry"), Principal: true),
            new("GrantedScopes", "Granted scopes", Output<string>("granted")),
            new("UpdatedRefreshToken", "New refresh token", Output<SecureString>("replacement")),
            new("BearerToken", "Plain text bearer token", Output<string>("text")));

    [Fact]
    public Task ClearBindsAnOptionalDiskSwitchAndResult() =>
        Verify<ClearTokenCacheViewModel>(new ClearTokenCache(), "Clear Token Cache",
            new("ClearDisk", "Clear Windows disk cache", Input<bool>("clearFiles"), Principal: true),
            new("Cleared", "Cleared", Output<bool>("cleared"), Principal: true));

    [Fact]
    public Task GraphQLBindsTheRequestLimitsAndResults() =>
        Verify<SendGraphQLRequestViewModel>(new SendGraphQLRequest(), "Send GraphQL Request",
            new("Endpoint", "Endpoint", Input<string>("vEndpoint"), Principal: true, Required: true),
            new("Query", "Query", Input<string>("vQuery"), Principal: true, Required: true),
            new("OperationName", "Operation name", Input<string>("vOperationName")),
            new("Variables", "Variables", Input<Dictionary<string, object>>("vVariables"), Principal: true),
            new("VariablesJson", "Variables JSON", Input<string>("vVariablesJson")),
            new("AccessToken", "Access token", Input<SecureString>("vAccessToken")),
            new("Headers", "Headers", Input<Dictionary<string, string>>("vHeaders")),
            new("TimeoutMs", "Timeout in milliseconds", Input<int>("vTimeoutMs")),
            new("ConnectionPath", "Connection path", Input<string>("vConnectionPath")),
            new("MaxPages", "Maximum pages", Input<int>("vMaxPages")),
            new("MaxItems", "Maximum items", Input<int>("vMaxItems")),
            new("DataJson", "Data JSON", Output<string>("vDataJson"), Principal: true),
            new("Truncated", "Truncated", Output<bool>("vTruncated")));

    // Signature activities
    [Fact]
    public Task CreateJwtBindsEachProperty() =>
        Verify<CreateJwtViewModel>(new CreateJwt(), "Create JWT",
            new("Algorithm", "Algorithm", JwtAlgorithm.ES256, Principal: true),
            new("Issuer", "Issuer", Input<string>("vIssuer"), Principal: true),
            new("Subject", "Subject", Input<string>("vSubject"), Principal: true),
            new("Audience", "Audience", Input<string>("vAudience"), Principal: true),
            new("ClaimsJson", "Additional claims", Input<string>("vClaimsJson")),
            new("LifetimeSeconds", "Lifetime in seconds", Input<int>("vLifetimeSeconds")),
            new("KeyId", "Key ID", Input<string>("vKeyId")),
            new("PrivateKey", "Private key", Input<SecureString>("vPrivateKey")),
            new("PfxPath", "Certificate file", Input<string>("vPfxPath")),
            new("PfxPassword", "Certificate password", Input<SecureString>("vPfxPassword")),
            new("CertificateThumbprint", "Certificate thumbprint", Input<string>("vCertificateThumbprint")),
            new("UseMachineStore", "Use machine store", Input<bool>("vUseMachineStore")),
            new("Secret", "Shared secret", Input<SecureString>("vSecret")),
            new("SecretEncoding", "Shared secret encoding", SecretEncoding.Hex),
            new("ExposeToken", "Allow plain text output", Input<bool>("vExposeToken")),
            new("Token", "Token", Output<SecureString>("vToken"), Principal: true),
            new("ExpiresAt", "Expires at", Output<DateTimeOffset>("vExpiresAt")),
            new("PlainTextToken", "Plain text token", Output<string>("vPlainTextToken")));

    [Fact]
    public Task ValidateJwtBindsEachProperty() =>
        Verify<ValidateJwtViewModel>(new ValidateJwt(), "Validate JWT",
            new("Token", "Token", Input<string>("vToken"), Principal: true, Required: true),
            new("AllowedAlgorithms", "Allowed algorithms", Input<string>("vAllowedAlgorithms"), Principal: true, Required: true),
            new("Issuer", "Issuer", Input<string>("vIssuer"), Principal: true, Required: true),
            new("Audience", "Audience", Input<string>("vAudience"), Principal: true, Required: true),
            new("JwksUrl", "Key set URL", Input<string>("vJwksUrl"), Principal: true),
            new("PublicKey", "Public key", Input<string>("vPublicKey")),
            new("Secret", "Shared secret", Input<SecureString>("vSecret")),
            new("SecretEncoding", "Shared secret encoding", SecretEncoding.Hex),
            new("ClockToleranceSeconds", "Clock tolerance in seconds", Input<int>("vClockToleranceSeconds")),
            new("ThrowOnInvalid", "Throw on invalid", Input<bool>("vThrowOnInvalid")),
            new("IsValid", "Is valid", Output<bool>("vIsValid"), Principal: true),
            new("FailureReason", "Failure reason", Output<string>("vFailureReason")),
            new("ClaimsJson", "Claims", Output<string>("vClaimsJson"), Principal: true),
            new("HeaderJson", "Header", Output<string>("vHeaderJson")),
            new("ExpiresAt", "Expires at", Output<DateTimeOffset>("vExpiresAt")));

    [Fact]
    public Task SignAwsRequestBindsEachProperty() =>
        Verify<SignAwsRequestViewModel>(new SignAwsRequest(), "Sign AWS Request",
            new("Method", "Method", Input<string>("vMethod"), Principal: true),
            new("Url", "URL", Input<string>("vUrl"), Principal: true, Required: true),
            new("Region", "Region", Input<string>("vRegion"), Principal: true, Required: true),
            new("Service", "Service", Input<string>("vService"), Principal: true, Required: true),
            new("AccessKeyId", "Access key ID", Input<string>("vAccessKeyId"), Principal: true, Required: true),
            new("SecretAccessKey", "Secret access key", Input<SecureString>("vSecretAccessKey"), Principal: true, Required: true),
            new("SessionToken", "Session token", Input<SecureString>("vSessionToken")),
            new("Headers", "Headers", Input<Dictionary<string, string>>("vHeaders")),
            new("BodyText", "Body text", Input<string>("vBodyText")),
            new("BodyBytes", "Body bytes", Input<byte[]>("vBodyBytes")),
            new("SignedHeaders", "Signed headers", Output<Dictionary<string, string>>("vSignedHeaders"), Principal: true));

    [Fact]
    public Task VerifyWebhookSignatureBindsEachProperty() =>
        Verify<VerifyWebhookSignatureViewModel>(new VerifyWebhookSignature(), "Verify Webhook Signature",
            new("Preset", "Sender", WebhookPreset.Custom, Principal: true),
            new("Headers", "Headers", Input<Dictionary<string, string>>("vHeaders"), Principal: true, Required: true),
            new("BodyText", "Body text", Input<string>("vBodyText"), Principal: true),
            new("BodyBytes", "Body bytes", Input<byte[]>("vBodyBytes"), Principal: true),
            new("Secret", "Secret", Input<SecureString>("vSecret"), Principal: true, Required: true),
            new("PreviousSecret", "Previous secret", Input<SecureString>("vPreviousSecret")),
            new("ToleranceSeconds", "Replay window in seconds", Input<int>("vToleranceSeconds")),
            new("SignatureHeader", "Signature header", Input<string>("vSignatureHeader")),
            new("SignaturePrefix", "Signature prefix", Input<string>("vSignaturePrefix")),
            new("SignatureEncoding", "Signature encoding", WebhookSignatureEncoding.Base64),
            new("Hash", "Hash", WebhookHash.Sha512),
            new("TimestampHeader", "Timestamp header", Input<string>("vTimestampHeader")),
            new("SignedContent", "Signed content", Input<string>("vSignedContent")),
            new("SecretEncoding", "Secret encoding", SecretEncoding.Hex),
            new("ThrowOnInvalid", "Throw on invalid", Input<bool>("vThrowOnInvalid")),
            new("IsValid", "Is valid", Output<bool>("vIsValid"), Principal: true),
            new("FailureReason", "Failure reason", Output<string>("vFailureReason")));

    private sealed record Field(string Name, string Label, object Binding, bool Principal = false, bool Required = false);

    private static InArgument<T> Input<T>(string name) => new(new Variable<T>(name));
    private static OutArgument<T> Output<T>(string name) => new(new Variable<T>(name));

    private static async Task Verify<TModel>(Activity activity, string title, params Field[] fields)
        where TModel : DesignPropertiesViewModel
    {
        var type = activity.GetType();
        using var stream = type.Assembly.GetManifestResourceStream("Super.Http.Activities.Resources.ActivitiesMetadata.json");
        Assert.NotNull(stream);
        using var catalog = JsonDocument.Parse(stream);
        var entry = Assert.Single(catalog.RootElement.GetProperty("Activities"u8).EnumerateArray(),
            item => item.GetProperty("FullName"u8).GetString() == type.FullName);
        Assert.Equal("HTTP", entry.GetProperty("CategoryKey"u8).GetString());
        Assert.Equal(type.Name, entry.GetProperty("ShortName"u8).GetString());
        Assert.Equal(title, entry.GetProperty("DisplayNameKey"u8).GetString());
        Assert.Equal(type.GetCustomAttribute<DescriptionAttribute>()?.Description, entry.GetProperty("DescriptionKey"u8).GetString());
        Assert.Equal(title, type.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName);
        Assert.Equal(title, activity.DisplayName);
        Assert.IsAssignableFrom<ISuppressArgumentCapture>(activity);

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        Assert.Equal(fields.Select(f => f.Name).Order(), properties.Select(p => p.Name).Order());
        foreach (var field in fields)
        {
            var property = type.GetProperty(field.Name)!;
            Assert.Equal(field.Binding.GetType(), property.PropertyType);
            property.SetValue(activity, field.Binding);
        }

        var designer = type.Assembly.GetType(entry.GetProperty("ViewModelType"u8).GetString()!, throwOnError: true)!;
        using var model = Assert.IsType<TModel>(Activator.CreateInstance(designer, new DesignServices()));
        var values = properties.Select(p => new DisplayPropertyValue
        {
            Name = p.Name, Value = p.GetValue(activity), IsVisible = true
        });
        await model.InitializeAsync([.. values]);
        var controls = await model.GetBrowsablePropertiesAsync();
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var property = type.GetProperty(field.Name)!;
            var design = Assert.IsAssignableFrom<DesignProperty>(designer.GetProperty(field.Name)!.GetValue(model));
            var control = Assert.Single(controls, p => p.Name == field.Name);
            Assert.Equal(property.PropertyType, design.PropertyType);
            Assert.Equal(i + 1, design.OrderIndex);
            Assert.Equal(field.Label, control.DisplayName);
            Assert.False(string.IsNullOrWhiteSpace(control.Tooltip));
            Assert.Equal(property.GetCustomAttribute<DescriptionAttribute>()?.Description, control.Tooltip);
            Assert.Equal(field.Required, property.IsDefined(typeof(RequiredArgumentAttribute)));
            Assert.Equal(field.Required, control.IsRequired);
            Assert.Equal(field.Principal, control.IsPrincipal);
            Assert.True(control.IsVisible);
            if (field.Binding is InArgument) Assert.True(control.SupportsExpressions);
            if (field.Binding is Argument) Assert.Same(field.Binding, control.Value);
            else Assert.Equal(field.Binding, control.Value);
        }

        if (model is GetOAuthTokenViewModel token)
        {
            Assert.Equal(ViewModelWidgetType.Dropdown, token.Grant.Widget.Type);
            Assert.Equal(ViewModelWidgetType.Dropdown, token.Authentication.Widget.Type);
            Assert.Equal(ViewModelWidgetType.Dropdown, token.SigningAlgorithm.Widget.Type);
            Assert.Equal(["ClientCredentials", "RefreshToken", "JwtBearer", "DeviceCode"],
                token.Grant.DataSource.Items.Select(item => item.Label));
            Assert.Equal(["Basic", "ClientSecretPost", "PrivateKeyJwt", "None"],
                token.Authentication.DataSource.Items.Select(item => item.Label));
            Assert.Equal(["PS256", "RS256"], token.SigningAlgorithm.DataSource.Items.Select(item => item.Label));
            token.Grant.Value = OAuthGrant.DeviceCode;
            token.Authentication.Value = OAuthClientAuthentication.None;
            token.SigningAlgorithm.Value = OAuthSigningAlgorithm.PS256;
            var changes = await token.AcceptChangesAsync();
            Assert.Contains(nameof(GetOAuthToken.Grant), changes.ChangedPropertyNames);
            Assert.Contains(nameof(GetOAuthToken.Authentication), changes.ChangedPropertyNames);
            Assert.Contains(nameof(GetOAuthToken.SigningAlgorithm), changes.ChangedPropertyNames);
        }
    }

    private sealed class DesignServices : IDesignServices
    {
        public T GetService<T>() => default!;
    }
}
