using System.Activities.Tracking;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private HashSet<string>? _scopeChildren;
    private Dictionary<string, ActivityPosition>? _positions;
    private bool _started;
    private bool _completed;
    /// <summary>Whether the workflow ended. Known without any subscription.</summary>
    internal bool HasEnded => _completed;
    private bool _unhandled;

    private bool Has(WorkflowEvents kinds) => (_subscribed & kinds) != 0;

    private static ActivityInfo Identity(ActivityInfo info)
        => new(info.Name, info.Id, info.InstanceId, info.TypeName);

    private ActivityInfo SafeIdentity(ActivityInfo info)
    {
        var name = Policy.Redaction.Redact(info.Name) ?? ValueRedaction.RedactedValue;
        return new(name, info.Id, info.InstanceId, info.TypeName);
    }

    private void Deliver(object record, DateTime time)
    {
        _firstEvent ??= time;
        _lastEvent = time;
        switch (record)
        {
            case ActivityStateRecord state:
                Dispatch(state, time);
                break;
            case ActivityScheduledRecord scheduled when _scopeChildren != null || Has(WorkflowEvents.Hierarchy):
                Scheduled(scheduled, time);
                break;
            case BookmarkResumptionRecord bookmark when Has(WorkflowEvents.Bookmarks):
                var resumed = new BookmarkResumedEvent(ContextFor(bookmark.InstanceId), time, bookmark.RecordNumber,
                    Policy.Redaction.Redact(bookmark.BookmarkName) ?? ValueRedaction.RedactedValue, SafeIdentity(Identity(bookmark.Owner)));
                Notify(WorkflowEvents.Bookmarks, nameof(IWorkflowEventExtension.OnBookmarkResumed),
                    resumed, static (extension, e) => extension.OnBookmarkResumed(e));
                break;
            case CancelRequestedRecord cancel when Has(WorkflowEvents.Cancellation):
                var canceled = new CancelRequestedEvent(ContextFor(cancel.InstanceId), time, cancel.RecordNumber,
                    SafeIdentity(Identity(cancel.Child)), cancel.Activity == null ? null : SafeIdentity(Identity(cancel.Activity)));
                Notify(WorkflowEvents.Cancellation, nameof(IWorkflowEventExtension.OnCancelRequested),
                    canceled, static (extension, e) => extension.OnCancelRequested(e));
                break;
            case FaultPropagationRecord fault when Has(WorkflowEvents.Faults):
                KeepVolume();
                Propagate(fault, time);
                break;
            case PendingFault early when Has(WorkflowEvents.Faults):
                KeepVolume();
                ReplayFault(early);
                break;
            case CodeFaultHandled handled when Has(WorkflowEvents.Faults):
                SettleFault(handled.Handler, handled.Number, time);
                break;
            case WorkflowInstanceRecord instance:
                WorkflowState(instance, time);
                break;
        }
    }

    // Keep allocations for delayed snapshots off the activity-state path.
    private void Propagate(FaultPropagationRecord fault, DateTime time) =>
        NoteFault(fault.FaultSource.InstanceId, fault.FaultHandler?.InstanceId, fault.RecordNumber, time,
            () => SnapshotFault(fault, time));

    private void ReplayFault(PendingFault early) =>
        NoteFault(early.Source.InstanceId, early.Handler, early.Number, early.Time, () => early);

    private void Scheduled(ActivityScheduledRecord scheduled, DateTime time)
    {
        _spans?.Schedule(scheduled.Activity, scheduled.Child);
        // Parallel branches can be scheduled in the opposite order from execution.
        // Definition IDs repeat in a loop. Only the live instance IDs identify this edge.
        var parent = scheduled.Activity?.InstanceId;
        var inherited = parent == null ? null : _positions?.GetValueOrDefault(parent);
        var scope = inherited?.Scope;
        if (parent != null && _scopeChildren?.Contains(scheduled.Child.Id) == true)
            scope = new SuperScopeInfo(parent, scope);

        if (!Has(WorkflowEvents.Hierarchy))
        {
            if (scope == null) return;
            // Tracking can run after the execution property has already gone out of
            // scope. Keep the instance chain without exposing parent/depth metadata.
            (_positions ??= new(StringComparer.Ordinal))[scheduled.Child.InstanceId] =
                inherited is { Parent: null, Depth: null } && inherited.Scope == scope
                    ? inherited
                    : new ActivityPosition(null, null, scope);
            return;
        }

        int? depth = parent == null ? 0 : inherited?.Depth + 1;
        (_positions ??= new(StringComparer.Ordinal))[scheduled.Child.InstanceId] = new ActivityPosition(parent, depth, scope);
        var e = new ActivityScheduledEvent(ContextFor(scheduled.InstanceId), time, scheduled.RecordNumber,
            SafeIdentity(Identity(scheduled.Child)), parent, depth);
        Notify(WorkflowEvents.Hierarchy, nameof(IWorkflowEventExtension.OnActivityScheduled),
            e, static (extension, item) => extension.OnActivityScheduled(item));
    }

    private void WorkflowState(WorkflowInstanceRecord record, DateTime time)
    {
        if (_completed) return;
        if (record.State == WorkflowInstanceStates.UnhandledException)
        {
            _unhandled = true;
            KeepVolume();
            if (record is not WorkflowInstanceUnhandledExceptionRecord fault) return;
            if (Has(WorkflowEvents.Faults)) Unhandled(fault, time);
            // Without fault records this is the only sign that an input failed.
            else if (fault.FaultSource is { } source) _spans?.FaultRaised(source.InstanceId, null);
            return;
        }

        // CoreWF reports Terminated both for explicit termination and for an uncaught fault.
        RunOutcome? outcome = record.State switch
        {
            WorkflowInstanceStates.Completed => RunOutcome.Closed,
            WorkflowInstanceStates.Aborted => RunOutcome.Aborted,
            WorkflowInstanceStates.Canceled => RunOutcome.Canceled,
            WorkflowInstanceStates.Terminated => _unhandled ? RunOutcome.Faulted : RunOutcome.Terminated,
            _ => null
        };
        if (outcome is { } end)
        {
            _completed = true;
            SinkPipeline.ShareTimeouts(() => Complete(record, end, time));
            return;
        }

        if (record.State is WorkflowInstanceStates.Persisted or WorkflowInstanceStates.Unloaded)
        {
            _tail?.PartialFlush();
            CommitSpans();
        }
        NotifyState(record, time);
        // CoreWF reports both states before it asks the store to save. The save has to finish in the time that is left.
        if (record.State == WorkflowInstanceStates.Persisted)
            Configuration?.Health.Sinks.Drain(WorkflowReload.HostShare(_hostTimeout));
        // The last spans follow after the save, so wait there.
        else if (record.State == WorkflowInstanceStates.Unloaded) Configuration?.Health.Sinks.BeginFlush();
    }

    private void Complete(WorkflowInstanceRecord record, RunOutcome outcome, DateTime time)
    {
        try
        {
            FinishFaults(record.RecordNumber, time);
            FinishActivities(outcome, time);
            // An extension can send its last events in this callback, and the summary counts them. So only
            // wait for the activities here, and not for their confirmations. That would use up the time for the last
            // events. Without a summary they can leave for good.
            if (_summarizer != null) Configuration?.Health.Sinks.Settle(sent: true);
            else FinishDelivery(outcome);
            if (Has(WorkflowEvents.Lifecycle))
            {
                var completed = new RunCompletedEvent(ContextFor(record.InstanceId), time, record.RecordNumber, outcome);
                Notify(WorkflowEvents.Lifecycle, nameof(IWorkflowEventExtension.OnRunCompleted),
                    completed, static (extension, item) => extension.OnRunCompleted(item));
            }
            FinishDelivery(outcome);
        }
        finally { Dispose(); }
    }

    private void NotifyState(WorkflowInstanceRecord record, DateTime time)
    {
        if (!Has(WorkflowEvents.Lifecycle)) return;
        var e = new WorkflowEvent(ContextFor(record.InstanceId), time, record.RecordNumber);
        switch (record.State)
        {
            case WorkflowInstanceStates.Started when !_started:
                _started = true;
                Notify(WorkflowEvents.Lifecycle, nameof(IWorkflowEventExtension.OnRunStarted),
                    e, static (extension, item) => extension.OnRunStarted(item));
                break;
            case WorkflowInstanceStates.Persisted:
                Notify(WorkflowEvents.Lifecycle, nameof(IWorkflowEventExtension.OnPersisted),
                    e, static (extension, item) => extension.OnPersisted(item));
                break;
            case WorkflowInstanceStates.Unloaded:
                Notify(WorkflowEvents.Lifecycle, nameof(IWorkflowEventExtension.OnUnloaded),
                    e, static (extension, item) => extension.OnUnloaded(item));
                break;
            case WorkflowInstanceStates.Resumed:
                Notify(WorkflowEvents.Lifecycle, nameof(IWorkflowEventExtension.OnResumed),
                    e, static (extension, item) => extension.OnResumed(item));
                break;
        }
    }

    private void Notify<T>(WorkflowEvents kind, string callback, T data, Action<IWorkflowEventExtension, T> call)
        where T : WorkflowEvent
    {
        foreach (var (listener, kinds) in _listeners)
        {
            if ((kinds & kind) == 0 || Skip(listener)) continue;
            try
            {
                call(listener, data);
                Failures.RecordSuccess(listener, callback);
            }
            catch (Exception ex)
            {
                // Observer errors can include the fault message or a bookmark name.
                Failures.RecordFailure(listener, callback, _root == null ? null : Policy.Redaction.Redact(_root.DisplayName),
                    ex, includeMessage: false);
            }
        }
    }
}
