using System.Activities;
using System.Runtime.ExceptionServices;
using Super.Extensions;
using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>
/// An activity that sends one request to the server of the <see cref="McpClientScope"/> around it. Each run writes one
/// audit record.
/// </summary>
public abstract class McpActivity : NativeActivity, ISuppressArgumentCapture
{
    private readonly Variable<McpCall?> _call = new();
    private readonly ActivityAction<Func<CancellationToken, Task>> _step = AsyncStep.Create();

    private protected McpActivity() { }

    /// <summary>Reads the inputs. An invalid one ends the activity before there is a call.</summary>
    private protected abstract McpCall Prepare(NativeActivityContext context, McpConnection connection);

    /// <summary>Sets the outputs from the answer.</summary>
    private protected abstract void Complete(NativeActivityContext context, McpConnection connection, McpCall call);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddImplementationVariable(_call);
        metadata.AddImplementationDelegate(_step);
    }

    /// <inheritdoc />
    protected sealed override void Execute(NativeActivityContext context)
    {
        var connection = Connection(context);
        var call = Prepare(context, connection);
        call.Describe(connection.Target.Label);
        try
        {
            if (call.Tool != null) connection.Policy.Demand(connection.Target, call.Tool);
            // Each record counts as an AI call, so each activity asks before it.
            SuperExtensions.EnsureAiBudget(context);
        }
        catch (Exception error) when (error is McpNotAllowedException or AiBudgetExceededException)
        {
            call.Record.Outcome = AiCallOutcome.Blocked;
            // Without an error type the allow-list was the reason.
            if (error is AiBudgetExceededException) call.Record.ErrorType = error.GetType().FullName;
            SuperExtensions.TryRecordAiCall(context, this, call.Record);
            throw;
        }
        _call.Set(context, call);
        var trace = SuperExtensions.TryDispatcherFor(context) is { Initialized: true } dispatcher
            ? dispatcher.TraceContextFor(context.WorkflowInstanceId) : null;
        context.ScheduleAction(_step, cancellation => call.RunAsync(trace, cancellation), OnDone);
    }

    private McpConnection Connection(NativeActivityContext context) => context.Properties.Find(McpConnection.Property) as McpConnection ??
        throw new McpException($"'{DisplayName}' needs an MCP Client Scope around it.");

    private void OnDone(NativeActivityContext context, ActivityInstance step)
    {
        var call = _call.Get(context)!;
        try
        {
            if (context.IsCancellationRequested)
            {
                context.MarkCanceled();
                return;
            }
            if (call.Failure is { } failure) ExceptionDispatchInfo.Throw(failure);
            try { Complete(context, Connection(context), call); }
            catch (Exception error) when (!ExceptionGuard.IsFatal(error))
            {
                (call.Record.Outcome, call.Record.ErrorType) = (AiCallOutcome.Failed, error.GetType().FullName);
                throw;
            }
        }
        finally { Report(context, call); }
    }

    /// <inheritdoc />
    protected sealed override void Abort(NativeActivityAbortContext context)
    {
        // The workflow ends without OnDone. The request may have arrived.
        if (_call.Get(context) is { } call) Report(context, call);
        base.Abort(context);
    }

    // An object produces one record at most, so reporting it again does nothing.
    private void Report(ActivityContext context, McpCall call)
    {
        if (call.Record.Outcome == AiCallOutcome.Unspecified) call.Record.Outcome = AiCallOutcome.Canceled;
        SuperExtensions.TryRecordAiCall(context, this, call.Record);
    }
}
