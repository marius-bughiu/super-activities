using System.Activities;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class SignAwsRequest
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
        var keys = new AwsKeys(AccessKeyId.Get(context) ?? "", OAuthEndpoint.Read(SecretAccessKey.Get(context)) ?? "",
            OAuthEndpoint.Read(SessionToken?.Get(context)));
        byte[] body = SigningInput.Body(BodyBytes?.Get(context), BodyText?.Get(context)) ?? [];
        SignedHeaders?.Set(context, AwsRequest.Sign(Method?.Get(context) ?? "GET", Url.Get(context), Region.Get(context),
            Service.Get(context), Headers?.Get(context), body, keys, DateTimeOffset.UtcNow));
    }
}
