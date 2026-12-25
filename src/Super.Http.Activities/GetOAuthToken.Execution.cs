using System.Activities;
using System.Security;
using Super.Extensions;
using Super.Shared;
using UiPath.Robot.Activities.Api;

namespace Super.Http.Activities;

public sealed partial class GetOAuthToken
{
    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    private OAuthRequest ReadRequest(AsyncCodeActivityContext context)
    {
        Guid? attended = null;
        if (Grant == OAuthGrant.DeviceCode)
        {
            if (!DeviceAuthorization.Allowed(context.GetExtension<IExecutorRuntime>(),
                    OperatingSystem.IsWindows() && Environment.UserInteractive))
                throw OAuthFailure.Attended();
            attended = context.WorkflowInstanceId;
        }
        return new OAuthRequest
        {
            Endpoint = OAuthEndpoint.Https(TokenEndpoint.Get(context)),
            Client = ClientId.Get(context),
            Profile = ReadProfile(context),
            Grant = Grant,
            Authentication = Authentication,
            Scopes = Scopes?.Get(context) ?? "",
            Secret = OAuthEndpoint.Read(ClientSecret?.Get(context)),
            Refresh = OAuthEndpoint.Read(RefreshToken?.Get(context)),
            Assertion = OAuthEndpoint.Read(JwtAssertion?.Get(context)),
            DeviceUrl = DeviceAuthorizationEndpoint?.Get(context),
            AttendedWorkflow = attended,
            Pfx = PfxPath?.Get(context),
            Thumbprint = CertificateThumbprint?.Get(context),
            MachineStore = UseMachineStore?.Get(context) == true,
            KeyId = KeyId?.Get(context),
            Audience = Audience?.Get(context),
            SigningAlgorithm = SigningAlgorithm,
            MutualTls = UseMutualTls?.Get(context) == true,
            Disk = CacheOnDisk?.Get(context) == true,
            Skew = RefreshSkewSeconds?.Get(context) ?? 60,
            Password = PfxPassword?.Get(context)?.Copy()
        };
    }

    // SUPER_DISABLED also turns off this settings reader. Fail instead of sending
    // credentials through another proxy or trust store.
    private static HttpProfile ReadProfile(ActivityContext context)
    {
        try { return OutboundHttp.Resolve(SuperExtensions.SettingsForRun(context)).Profile; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { throw OAuthFailure.Outbound(); }
    }

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        OAuthRequest request;
        try { request = ReadRequest(context); }
        catch (OAuthFailure) { throw; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { throw OAuthFailure.Invalid(); }
        var cancellation = new CancellationTokenSource();
        context.UserState = cancellation;
        var done = new TaskCompletionSource<OAuthResult>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        // Keep certificate loading, DPAPI and any interactive prompt off the workflow scheduler.
        _ = Task.Run(() => ExecuteAsync(request, done, callback, cancellation.Token));
        return done.Task;
    }

    private static async Task ExecuteAsync(OAuthRequest request, TaskCompletionSource<OAuthResult> done,
        AsyncCallback callback, CancellationToken token)
    {
        try
        {
            done.TrySetResult(await request.GetAsync(OAuthCache.Shared, token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { done.TrySetCanceled(token); }
        catch (OAuthFailure ex) { done.TrySetException(ex); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            done.TrySetException(new OAuthFailure("Cannot acquire an OAuth token. Check certificate, network and cache settings."));
        }
        finally { request.Password?.Dispose(); }
        callback(done.Task);
    }

    /// <inheritdoc />
    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

    /// <inheritdoc />
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var cancellation = (CancellationTokenSource)context.UserState;
        if (context.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }

        var token = ((Task<OAuthResult>)result).GetAwaiter().GetResult();
        AccessToken?.Set(context, Secure(token.AccessToken));
        GrantedScopes?.Set(context, token.Scopes);
        UpdatedRefreshToken?.Set(context, token.RefreshToken == null ? null! : Secure(token.RefreshToken));
        ExpiresAt?.Set(context, token.ExpiresAt ?? DateTimeOffset.MinValue);
        BearerToken?.Set(context, ExposeBearerToken?.Get(context) == true ? token.AccessToken : string.Empty);
    }

    private static SecureString Secure(string text)
    {
        var result = new SecureString();
        foreach (char ch in text) result.AppendChar(ch);
        result.MakeReadOnly();
        return result;
    }
}
