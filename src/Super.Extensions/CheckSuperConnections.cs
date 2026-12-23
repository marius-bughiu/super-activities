using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>Check the HTTP destinations registered in this binding without sending telemetry.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks registered destinations with HEAD requests and updates Get Super Status.")]
public sealed class CheckSuperConnections : AsyncCodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Check Super Connections";
    internal const string StatusDescription = "Optional SuperStatus snapshot with the last connectivity result for each registered HTTP sink.";

    /// <summary>Creates an on-demand connectivity check.</summary>
    public CheckSuperConnections() => DisplayName = DefaultDisplayName;

    /// <summary>The updated snapshot. A sink without a registered HTTP destination has no check result.</summary>
    [Description(StatusDescription)]
    public OutArgument<SuperStatus>? Status { get; set; } = new();

    /// <summary>Share the current binding without initializing or retrying attachment.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Start bounded checks without keeping the activity context on the worker.</summary>
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var run = SuperExtensions.StateFor(context).Current;
        var dispatcher = run == null ? null : SuperExtensions.TryDispatcherFor(context);
        var cancellation = new CancellationTokenSource();
        context.UserState = cancellation;
        var completion = new TaskCompletionSource(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = CheckAsync(run, dispatcher, completion, callback, cancellation.Token);
        return completion.Task;
    }

    private static async Task CheckAsync(RunConfiguration? run, ExtensionDispatchTrackingParticipant? dispatcher,
        TaskCompletionSource completion,
        AsyncCallback callback, CancellationToken token)
    {
        try
        {
            if (run != null) await OutboundHttp.CheckRegisteredAsync(run, token, dispatcher).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            completion.TrySetCanceled(token);
        }
        catch (Exception ex) { completion.TrySetException(ex); }
        callback(completion.Task);
    }

    /// <summary>Cancel pending requests when the workflow is canceled.</summary>
    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

    /// <summary>Publish the completed snapshot on the workflow thread.</summary>
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var cancellation = (CancellationTokenSource)context.UserState;
        if (context.IsCancellationRequested && cancellation.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }
        ((Task)result).GetAwaiter().GetResult();
        Status?.Set(context, SuperExtensions.StatusForRun(context));
    }
}
