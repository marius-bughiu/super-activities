using System.Activities.Tracking;

namespace Super.Extensions;

// A handler can run for a long time before its decision is known. This names the exception
// as soon as it propagates, directly after the source's own Faulted state was delivered.
internal interface IFaultTypeListener
{
    void OnFaultPropagated(FaultPropagatedEvent context);
}

internal sealed record FaultPropagatedEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    string InstanceId, string ExceptionType) : WorkflowEvent(Run, EventTime, RecordNumber);

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // Without these records a listener should not wait for the exception type.
    internal bool ObservesFaults => Has(WorkflowEvents.Faults);

    private sealed record PendingFault(Guid InstanceId, DateTime Time, long Number, ActivityInfo Source,
        string? Handler, FaultKind Kind, ExceptionInfo Exception, FaultEvidence? Evidence);

    // Keep only unresolved faults. A candidate handler can decline or rethrow the original.
    private Dictionary<string, PendingFault>? _faults;

    // A catch handler can bind new settings between propagation and delivery.
    // Keep the outcome, but never retain the raw message to re-filter it.
    private void ForgetPendingMessages()
    {
        if (_faults is not { Count: > 0 }) return;
        foreach (var (key, pending) in _faults)
        {
            // Keep the opaque occurrence key so a later save or rethrow
            // still knows about an earlier write. Discard all former details.
            var evidence = pending.Evidence;
            if (evidence != null)
            {
                evidence.Key.Identity.Restricted = true;
                evidence = new(evidence.Key, evidence.Time, "unavailable", [], [], false);
            }
            _faults[key] = pending with { Exception = pending.Exception with { Message = null }, Evidence = evidence };
        }
    }

    private PendingFault SnapshotFault(FaultPropagationRecord record, DateTime time)
        => SnapshotFault(record, time, record.FaultSource, record.FaultHandler?.InstanceId, record.Fault);

    private PendingFault SnapshotFault(TrackingRecord record, DateTime time, ActivityInfo source, string? handler, Exception error)
    {
        var type = error.GetType();
        var kind = FaultKind.System;
        for (var current = type; current != null; current = current.BaseType)
        {
            // UiPath.System.Activities is optional and loaded by the Robot.
            if (current.FullName == "UiPath.Core.BusinessRuleException")
            {
                kind = FaultKind.Business;
                break;
            }
        }

        int sensitiveValueCount = Configuration?.SensitiveValueCount ?? 0;
        string? message = null;
        if (Ready && EnsureMap().TryGetValue(source.Id, out var definition) &&
            !SuppressesCapture(definition.Activity) && !Policy.Excludes(definition.Activity) &&
            !Policy.Redaction.IsSensitiveType(type) && !Policy.Redaction.IsSensitiveName("ExceptionMessage"))
        {
            // The Message getter is virtual. Do not retain or log the actual exception if it fails.
            try { message = Policy.Redaction.TryWrite(error.Message); }
            catch (Exception) { }
        }
        var info = new ExceptionInfo(type.FullName ?? type.Name, message);
        return new PendingFault(record.InstanceId, time, record.RecordNumber, Identity(source), handler, kind, info,
            Ready ? CaptureEvidence(source, error, info, time, sensitiveValueCount) : null);
    }

    private void NoteFault(string source, string? handler, long number, DateTime time, Func<PendingFault> snapshot)
    {
        _faults ??= new(StringComparer.Ordinal);
        // Live and replayed propagation both advance the handler. Keep the first observation
        // and never read a message again, even if binding happened between the two records.
        bool known = _faults.TryGetValue(source, out var first);
        var fault = _faults[source] = known ? first! with { Handler = handler } : snapshot();
        _spans?.FaultRaised(source, Describe(fault));
        if (!known)
            Notify(WorkflowEvents.Faults, nameof(IFaultTypeListener.OnFaultPropagated),
                new FaultPropagatedEvent(ContextFor(fault.InstanceId), fault.Time, fault.Number, source, fault.Exception.TypeName),
                static (extension, item) => (extension as IFaultTypeListener)?.OnFaultPropagated(item));
        // A retry scope stays open while it handles one fault after the other. Report the earlier one last,
        // because a listener expects the type of an exception directly after its source's state.
        if (handler != null) SettleFaults(handler, number, time, except: source);
    }

    private void Unhandled(WorkflowInstanceUnhandledExceptionRecord record, DateTime time)
    {
        if (record.FaultSource == null) return;
        var fault = _faults?.Remove(record.FaultSource.InstanceId, out var pending) == true
            ? pending
            : SnapshotFault(record, time, record.FaultSource, null, record.UnhandledException);
        ReportFault(fault, handled: false, record.RecordNumber, time);
    }

    // A handler that declines a fault passes it on before anything else can reach it. So a fault that still
    // names the handler when it ends in any state, or when another fault arrives, was handled there.
    // This leaves at most one undecided fault for each open handler.
    private void SettleFaults(string handler, long number, DateTime time, string? except = null)
    {
        if (_faults is not { Count: > 0 }) return;
        foreach (var (source, fault) in _faults)
        {
            if (fault.Handler != handler || source == except) continue;
            _faults.Remove(source);
            ReportFault(fault, handled: true, number, time);
        }
    }

    private void FinishFaults(long number, DateTime time)
    {
        if (_faults == null) return;
        foreach (var fault in _faults.Values) ReportFault(fault, fault.Handler != null, number, time);
        _faults = null;
    }

    private void ReportFault(PendingFault fault, bool handled, long number, DateTime time)
    {
        // A handler can run arbitrarily many activities before closing or rethrowing.
        // Use the deciding record for ordering so those callbacks never need to wait.
        var info = fault.Exception;
        if (fault.Evidence is { } evidence && evidence.Key.SensitiveValueCount != (Configuration?.SensitiveValueCount ?? 0))
            info = info with { Message = null };
        _spans?.FaultDecided(fault.Source.InstanceId, handled, Describe(fault, handled, info.Message));
        var e = new ActivityFaultEvent(ContextFor(fault.InstanceId), fault.Time, number, SafeIdentity(fault.Source),
            handled, fault.Kind, info)
        {
            FirstPropagationRecordNumber = fault.Number,
            DecisionTime = time
        };
        CurrentFault = fault.Evidence;
        try
        {
            Notify(WorkflowEvents.Faults, nameof(IWorkflowEventExtension.OnActivityFaulted),
                e, static (extension, item) => extension.OnActivityFaulted(item));
        }
        finally { CurrentFault = null; }
    }
}
