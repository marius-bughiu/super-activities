using System.Activities;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class ClearTokenCache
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
        try { OAuthCache.Shared.Clear(ClearDisk?.Get(context) == true); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { throw OAuthFailure.Caching(); }
        Cleared?.Set(context, true);
    }
}
