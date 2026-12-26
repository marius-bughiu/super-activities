using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>
/// Turns the callbacks of one run into records of its classified actions. The security event forwarder and
/// the audit trail each keep one, so both see the same actions with the same outcome.
/// </summary>
internal sealed class SecurityActivityTracker(ExtensionDispatchTrackingParticipant owner, SecurityActivityMap map,
    bool captureInputs, bool fingerprints, Action<SecurityRecord> offer)
{
    // Actions that have started and not ended, with the number of values known to be secret at that time.
    private readonly Dictionary<string, (ExtensionExecutionContext Start, string Kind, int Secrets)> _running = new(StringComparer.Ordinal);
    private (SecurityRecord Record, string Instance)? _fault;
    private string? _unhandled;

    private int Secrets => owner.Configuration is { } run ? run.SensitiveValueCount + run.Secrets.Generation : 0;

    internal static bool Applies(SecurityActivityMap map, Activity activity) => RuntimeScope.Dispatcher is { } owner &&
        map.Classify(SecurityActivityMap.TypeName(activity.GetType()), owner.Policy.Rules.For(activity).SecurityEvent) != null;

    /// <summary>The event for an activity, or null if it has none or the run's filters leave it out.</summary>
    internal static string? Kind(ExtensionDispatchTrackingParticipant owner, SecurityActivityMap map, ExtensionExecutionContext context) =>
        owner.AllowsRecord(context)
            ? map.Classify(SecurityActivityMap.TypeName(context.DefinitionType), context.Settings.SecurityEvent) : null;

    internal void Started(ExtensionExecutionContext context, string kind)
    {
        if (_running.Count < ActivityTimings.Capacity) _running[context.Activity.InstanceId] = (context, kind, Secrets);
    }

    internal void Ended(ExtensionExecutionContext context) => _running.Remove(context.Activity.InstanceId);

    /// <summary>Offer an action now, or as soon as the runtime names the exception that ended it.</summary>
    internal void Action(ExtensionExecutionContext context, string kind)
    {
        Settle();
        var record = Create(context, kind, context.State, context.EventTime, context.Duration, captureInputs);
        if (context.State == ActivityStates.Faulted && owner.ObservesFaults) _fault = (record, context.Activity.InstanceId);
        else offer(record);
    }

    internal void Faulted(ActivityFaultEvent context)
    {
        Settle(context.FaultSource.InstanceId, context.Exception.TypeName);
        if (!context.Handled) _unhandled = context.Exception.TypeName;
    }

    internal void Completed(RunCompletedEvent context)
    {
        Settle();
        if (context.Outcome == RunOutcome.Aborted) Abort(context.EventTime);
        var record = new SecurityRecord(owner, context.Run, context.EventTime,
            context.Outcome == RunOutcome.Faulted ? "run.faulted" : "run.completed", context.Outcome.ToString());
        record.Failure(_unhandled);
        offer(record);
    }

    // Record what was running when the host aborted the run. The runtime reports nothing more about it.
    private void Abort(DateTime time)
    {
        foreach (var (start, kind, secrets) in _running.Values.OrderBy(action => action.Start.RecordNumber))
        {
            var elapsed = time - start.EventTime;
            // An input was cut to its length limit at the start. It can hold part of a credential that became known later.
            offer(Create(start, kind, nameof(RunOutcome.Aborted), time, elapsed >= TimeSpan.Zero ? elapsed : null,
                captureInputs && secrets == Secrets));
        }
        _running.Clear();
    }

    private SecurityRecord Create(ExtensionExecutionContext context, string kind, string outcome,
        DateTime time, TimeSpan? duration, bool inputs)
    {
        string type = SecurityActivityMap.TypeName(context.DefinitionType);
        var record = new SecurityRecord(owner, context.Run, time, kind, outcome);
        record.Activity(context.Activity, type, duration);
        if (inputs) record.Inputs(context, map.ReadsSecret(type, kind), fingerprints);
        return record;
    }

    // An enclosing step that faults while unwinding gets no exception of its own.
    internal void Settle(string? instance = null, string? type = null)
    {
        if (_fault is not { } fault) return;
        _fault = null;
        if (fault.Instance == instance) fault.Record.Failure(type);
        offer(fault.Record);
    }
}
