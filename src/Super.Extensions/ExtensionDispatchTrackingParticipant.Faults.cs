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
        string? Handler, FaultKind Kind, ExceptionInfo Exception, int SensitiveValueCount, FaultEvidence? Evidence);

    // Keep only unresolved faults. A candidate handler can decline or rethrow the original.
    private Dictionary<string, PendingFault>? _faults;
    // The source of the fault that each open handler works on. A run can have many of them in parallel.
    private Dictionary<string, string>? _handling;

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

    /// <summary>
    /// Withholds the messages of all exceptions that a private step in the code raised. Another step can raise
    /// each of them again on its own, such as the second one of Task.WhenAll or an inner exception.
    /// </summary>
    internal void Restrict(string step, IEnumerable<Exception> raised)
    {
        if (!EnsureMap().TryGetValue(step, out var definition) ||
            !SuppressesCapture(definition.Activity) && !Policy.Excludes(definition.Activity)) return;
        RestrictChain(raised);
    }

    // A workflow can also record the cause of a private step's exception on its own.
    private void RestrictChain(IEnumerable<Exception> raised)
    {
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var open = new Stack<Exception>(raised);
        while (open.TryPop(out var error))
        {
            if (!seen.Add(error)) continue;
            (_faultKeys ??= new()).GetValue(error, static _ => new FaultIdentity()).Restricted = true;
            if (error is AggregateException group)
                foreach (var inner in group.InnerExceptions) open.Push(inner);
            else if (error.InnerException is { } inner) open.Push(inner);
        }
    }

    private PendingFault SnapshotFault(FaultPropagationRecord record, DateTime time)
        => SnapshotFault(record, time, record.FaultSource, record.FaultHandler?.InstanceId, record.Fault);

    private PendingFault SnapshotFault(TrackingRecord record, DateTime time, ActivityInfo source, string? handler, Exception error)
    {
        var type = error.GetType();
        int sensitiveValueCount = Configuration?.SensitiveValueCount ?? 0;
        string? message = null;
        bool known = EnsureMap().TryGetValue(source.Id, out var definition);
        bool restricted = known && (SuppressesCapture(definition.Activity) || Policy.Excludes(definition.Activity));
        // Another step can raise the exception of a private one again or record it on a span.
        var identity = (_faultKeys ??= new()).GetValue(error, static _ => new FaultIdentity());
        restricted |= identity.Restricted;
        if (restricted) RestrictChain([error]);
        if (Ready && known && !restricted &&
            !Policy.Redaction.IsSensitiveType(type) && !Policy.Redaction.IsSensitiveName("ExceptionMessage") &&
            // Its message repeats those of the inner exceptions, which a step in the code can withhold.
            !(IsCode && error is AggregateException))
        {
            // The Message getter is virtual. Do not retain or log the actual exception if it fails.
            // Look for known credentials in the whole message. The length limit can leave only a part of one.
            try
            {
                string text = error.Message ?? string.Empty;
                message = Policy.Redaction.TryWrite(Configuration?.Scrub(text, credentialsOnly: true) ?? text);
            }
            catch (Exception) { }
        }
        var info = new ExceptionInfo(type.FullName ?? type.Name, message);
        return new PendingFault(record.InstanceId, time, record.RecordNumber, Identity(source), handler, KindOf(type), info, sensitiveValueCount,
            Ready ? CaptureEvidence(source, error, info, time, sensitiveValueCount) : null);
    }

    private static FaultKind KindOf(Type type)
    {
        // UiPath.System.Activities is optional and loaded by the Robot.
        for (var current = type; current != null; current = current.BaseType)
            if (current.FullName == "UiPath.Core.BusinessRuleException") return FaultKind.Business;
        return FaultKind.System;
    }

    private void NoteFault(string source, string? handler, long number, DateTime time, Func<PendingFault> snapshot)
    {
        _faults ??= new(StringComparer.Ordinal);
        // Live and replayed propagation both advance the handler. Keep the first observation
        // and never read a message again, even if binding happened between the two records.
        bool known = _faults.TryGetValue(source, out var first);
        if (known) Leave(first!);
        var fault = _faults[source] = known ? first! with { Handler = handler } : snapshot();
        _spans?.FaultRaised(source, Describe(fault));
        if (!known)
            Notify(WorkflowEvents.Faults, nameof(IFaultTypeListener.OnFaultPropagated),
                new FaultPropagatedEvent(ContextFor(fault.InstanceId), fault.Time, fault.Number, source, fault.Exception.TypeName),
                static (extension, item) => (extension as IFaultTypeListener)?.OnFaultPropagated(item));
        // A retry scope stays open while it handles one fault after the other. Report the earlier one last,
        // because a listener expects the type of an exception directly after its source's state.
        if (handler == null) return;
        SettleFault(handler, number, time);
        (_handling ??= new(StringComparer.Ordinal))[handler] = source;
    }

    private void Leave(PendingFault fault)
    {
        if (fault.Handler is { } handler && _handling?.GetValueOrDefault(handler) == fault.Source.InstanceId)
            _handling.Remove(handler);
    }

    private void Unhandled(WorkflowInstanceUnhandledExceptionRecord record, DateTime time)
    {
        if (record.FaultSource == null) return;
        if (_faults?.Remove(record.FaultSource.InstanceId, out var fault) == true) Leave(fault);
        else fault = SnapshotFault(record, time, record.FaultSource, null, record.UnhandledException);
        ReportFault(fault, handled: false, record.RecordNumber, time);
    }

    // A handler that declines a fault passes it on before anything else can reach it. So a fault that still
    // names the handler when it ends in any state, or when another fault arrives, was handled there.
    // This leaves at most one undecided fault for each open handler.
    private void SettleFault(string handler, long number, DateTime time)
    {
        if (_handling?.Remove(handler, out var source) == true && _faults!.Remove(source, out var fault))
            ReportFault(fault, handled: true, number, time);
    }

    private void FinishFaults(long number, DateTime time)
    {
        if (_faults == null) return;
        foreach (var fault in _faults.Values) ReportFault(fault, fault.Handler != null, number, time);
        _faults = null;
        _handling = null;
    }

    private void ReportFault(PendingFault fault, bool handled, long number, DateTime time)
    {
        // A handler can run arbitrarily many activities before closing or rethrowing.
        // Use the deciding record for ordering so those callbacks never need to wait.
        var info = fault.Exception;
        // The handler can have read a credential. A message that was cut before can hold a part of it.
        if (info.Message is { } message && fault.SensitiveValueCount != (Configuration?.SensitiveValueCount ?? 0))
            info = info with { Message = ValueRedaction.OriginalLength(message) == null ? Policy.Redaction.Redact(Scrub(message)) : null };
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
