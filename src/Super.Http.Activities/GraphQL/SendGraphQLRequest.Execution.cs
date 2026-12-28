using System.Activities;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

public sealed partial class SendGraphQLRequest
{
    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        OutboundHttp http;
        try { http = OutboundHttp.Resolve(SuperExtensions.SettingsForRun(context)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new InvalidOperationException("Cannot read Super.Extensions.OutboundHttp. Check the settings and SUPER_DISABLED.");
        }

        GraphQLRequest request;
        try
        {
            var token = OAuthEndpoint.Read(AccessToken?.Get(context));
            if (token == null && AccessToken?.Expression != null)
                throw new GraphQLInputException("The Access token expression returned no token.");
            request = new GraphQLRequest(Endpoint.Get(context), Query.Get(context), OperationName?.Get(context),
                Variables?.Get(context), VariablesJson?.Get(context), Headers?.Get(context), token,
                TimeoutMs?.Expression == null ? null : TimeoutMs.Get(context), ConnectionPath?.Get(context),
                MaxPages?.Expression == null ? 10 : MaxPages.Get(context),
                MaxItems?.Expression == null ? 1000 : MaxItems.Get(context));
        }
        catch (GraphQLInputException) { throw; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { throw new ArgumentException("Cannot read the GraphQL inputs."); }

        var cancellation = new CancellationTokenSource();
        context.UserState = cancellation;
        var done = new TaskCompletionSource<GraphQLResult>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { done.TrySetResult(await request.SendAsync(http, cancellation.Token).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { done.TrySetCanceled(cancellation.Token); }
            catch (OperationCanceledException) { done.TrySetException(new TimeoutException("The GraphQL request timed out.")); }
            catch (Exception ex) when (ex is GraphQLException or GraphQLInputException or GraphQLResponseException)
            {
                done.TrySetException(ex);
            }
            catch (HttpRequestException ex)
            {
                string message = ex.StatusCode is { } code ? $"The GraphQL endpoint returned HTTP status {(int)code}."
                    : "Cannot reach the GraphQL endpoint. Check the network and certificate settings.";
                done.TrySetException(new HttpRequestException(message, null, ex.StatusCode));
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                done.TrySetException(new InvalidOperationException("Cannot read the GraphQL response."));
            }
            callback(done.Task);
        });
        return done.Task;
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
        var answer = ((Task<GraphQLResult>)result).GetAwaiter().GetResult();
        DataJson?.Set(context, answer.Data);
        Truncated?.Set(context, answer.Truncated);
    }
}
