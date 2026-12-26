using System.Activities;
using System.Security.Cryptography.X509Certificates;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class CreateJwt
{
    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        int lifetime = SigningInput.Seconds(LifetimeSeconds?.Get(context), 300, 1, 86400, "The lifetime");
        var now = DateTimeOffset.UtcNow;
        string? secret = OAuthEndpoint.Read(Secret?.Get(context)), pem = OAuthEndpoint.Read(PrivateKey?.Get(context));
        string? pfx = PfxPath?.Get(context), thumbprint = CertificateThumbprint?.Get(context);
        var password = PfxPassword?.Get(context);
        var store = UseMachineStore?.Get(context) == true ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
        string token = JwtToken.Create(Algorithm, KeyId?.Get(context), Issuer?.Get(context), Subject?.Get(context),
            Audience?.Get(context), ClaimsJson?.Get(context), lifetime, now,
            data => SigningInput.Sign(Algorithm, data, secret, SecretEncoding, pem, pfx, password, thumbprint, store));
        Token?.Set(context, SigningInput.Secure(token));
        ExpiresAt?.Set(context, DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + lifetime));
        PlainTextToken?.Set(context, ExposeToken?.Get(context) == true ? token : "");
    }
}
