using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>
    /// Write one audit record of a call to a model, a tool or an agent. Call it in a <c>finally</c> block, so that a
    /// failed, canceled or blocked call has a record too. The same <paramref name="call"/> produces one record at most.
    /// </summary>
    /// <param name="context">Context of the activity that made the call.</param>
    /// <param name="caller">That activity, usually <c>this</c>. Its position in the workflow becomes part of the record.</param>
    /// <param name="call">What the caller knows about the call.</param>
    /// <returns>
    /// True when a sink accepted the record into its queue. Delivery can still fail. A problem with the record returns
    /// false and never throws. Throw an exception yourself if your activity must not go on without a record.
    /// </returns>
    public static bool TryRecordAiCall(ActivityContext context, Activity caller, AiCall call)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(call);
        if (TryDispatcherFor(context) is { } dispatcher)
            return dispatcher.TryRecordAiCall(context.WorkflowInstanceId,
                new(caller.DisplayName, caller.Id, context.ActivityInstanceId, SecurityActivityMap.TypeName(caller.GetType())), call);
        if (StateFor(context).Current is not { Disabled: true })
            LogDiagnostic(context, "SUPER-D014", "No AI record was written. Run Super Initialize first.");
        return false;
    }

    /// <summary>
    /// Write one audit record of an AI call that an extension saw in one of its callbacks. The record names the
    /// activity of the callback.
    /// </summary>
    /// <returns>True when a sink accepted the record. False outside a callback of the run that <paramref name="context"/> describes.</returns>
    public static bool TryRecordAiCall(ExtensionExecutionContext context, AiCall call)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(call);
        if (RuntimeScope.Dispatcher is not { } dispatcher) return false;
        if (dispatcher.Owns(context)) return dispatcher.TryRecordAiCall(context.Run.WorkflowInstanceId, context.Activity, call);
        RunHealth.Warn("SUPER-D014", "No AI record was written. An extension passed the context of another run.");
        return false;
    }
}
