using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>Optional records in addition to the activity callbacks on <see cref="IActivityExtension"/>.</summary>
[Flags]
public enum WorkflowEvents
{
    /// <summary>Keep ordinary activity callbacks without requesting additional records.</summary>
    None = 0,
    /// <summary>Observe workflow start, persistence, unload, resumption and completion.</summary>
    Lifecycle = 1,
    /// <summary>Observe each fault's source, classification and handling decision.</summary>
    Faults = 2,
    /// <summary>Observe activity scheduling and populate parent and depth information when available.</summary>
    Hierarchy = 4,
    /// <summary>Observe bookmark resumptions with the name and owner only.</summary>
    Bookmarks = 8,
    /// <summary>Observe requests to cancel an activity, including the workflow root.</summary>
    Cancellation = 16,
    /// <summary>Request every additional event category defined by this version.</summary>
    All = Lifecycle | Faults | Hierarchy | Bookmarks | Cancellation
}

/// <summary>Typed equivalent of the activity record state. Unknown keeps future string values readable.</summary>
public enum ActivityState
{
    /// <summary>Unrecognized state. See <see cref="ExtensionExecutionContext.State"/> for the original value.</summary>
    Unknown,
    /// <summary>The activity started. Delivery of the start record can follow execution of the activity body.</summary>
    Executing,
    /// <summary>The activity completed successfully.</summary>
    Closed,
    /// <summary>The activity failed. A handler can still allow the workflow to complete successfully.</summary>
    Faulted,
    /// <summary>The activity completed cancellation.</summary>
    Canceled
}

/// <summary>Outcome derived from the workflow instance's terminal tracking record.</summary>
public enum RunOutcome
{
    /// <summary>The workflow completed successfully, possibly after handling faults.</summary>
    Closed,
    /// <summary>The workflow terminated following an observed unhandled exception.</summary>
    Faulted,
    /// <summary>The workflow completed cancellation.</summary>
    Canceled,
    /// <summary>The runtime reported that the workflow instance was aborted.</summary>
    Aborted,
    /// <summary>The runtime reported termination without a preceding unhandled exception record.</summary>
    Terminated
}

/// <summary>Classification of the source exception, independent of whether the workflow handled it.</summary>
public enum FaultKind
{
    /// <summary>An exception outside the UiPath business rule exception hierarchy.</summary>
    System,
    /// <summary>A <c>UiPath.Core.BusinessRuleException</c> or a subclass of it.</summary>
    Business
}

/// <summary>
/// Optional workflow-wide observations. AppliesTo filters the original activity callbacks only.
/// For project discovery, declare these categories in <see cref="SuperInitialize.AdditionalEvents"/>
/// so the runtime can select records before the first activity runs.
/// </summary>
public interface IWorkflowEventExtension : IActivityExtension
{
    /// <summary>Read when registering the extension. Keep this value stable for the run.</summary>
    WorkflowEvents Subscriptions { get; }

    /// <summary>Observes the initial workflow start. Loading a persisted instance does not repeat this callback.</summary>
    void OnRunStarted(WorkflowEvent context) { }

    /// <summary>Reports the terminal outcome after pending faults have been resolved.</summary>
    void OnRunCompleted(RunCompletedEvent context) { }

    /// <summary>The runtime requested persistence. The store write can still fail.</summary>
    void OnPersisted(WorkflowEvent context) { }

    /// <summary>The runtime requested unload. The store write can still fail.</summary>
    void OnUnloaded(WorkflowEvent context) { }

    /// <summary>Observes the runtime's workflow resumption record. Bookmark resumptions have a separate callback.</summary>
    void OnResumed(WorkflowEvent context) { }

    /// <summary>Reports a scheduled activity instance and the parent relationship known at scheduling time.</summary>
    void OnActivityScheduled(ActivityScheduledEvent context) { }

    /// <summary>Reports a fault at its original source once the dispatcher determines how it was handled.</summary>
    void OnActivityFaulted(ActivityFaultEvent context) { }

    /// <summary>Reports the resumed bookmark and its owner without exposing the resumption payload.</summary>
    void OnBookmarkResumed(BookmarkResumedEvent context) { }

    /// <summary>Observes a cancellation request. The target's final state can still differ from Canceled.</summary>
    void OnCancelRequested(CancelRequestedEvent context) { }
}

/// <summary>
/// UTC event time and the sequence number of the runtime record that triggered delivery.
/// Several callbacks can share a record number when one record resolves multiple events.
/// </summary>
public record WorkflowEvent(RunContext Run, DateTime EventTime, long RecordNumber);

/// <summary>Workflow outcome and the terminal record that established it.</summary>
/// <param name="Run">Identity of the workflow instance at completion.</param>
/// <param name="EventTime">UTC time CoreWF created the terminal record.</param>
/// <param name="RecordNumber">Sequence number of the terminal record within the workflow.</param>
/// <param name="Outcome">Final state, accounting for an unhandled fault preceding termination.</param>
public sealed record RunCompletedEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    RunOutcome Outcome) : WorkflowEvent(Run, EventTime, RecordNumber);

/// <summary>The scheduled child. Depth is zero at the root and null if ancestry is unavailable.</summary>
public sealed record ActivityScheduledEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    ActivityInfo Activity, string? ParentInstanceId, int? Depth) : WorkflowEvent(Run, EventTime, RecordNumber);

/// <summary>A snapshot that excludes the original exception, stack, inner exceptions and Data.</summary>
public sealed record ExceptionInfo(string TypeName, string? Message);

/// <summary>
/// The original source and the observed handling decision. EventTime is the first observation
/// of the fault. RecordNumber identifies the record that established the handling decision.
/// Treat even filtered messages as sensitive.
/// </summary>
public sealed record ActivityFaultEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    ActivityInfo FaultSource, bool Handled, FaultKind Kind, ExceptionInfo Exception)
    : WorkflowEvent(Run, EventTime, RecordNumber)
{
    /// <summary>First propagation number, or the unhandled record number if no propagation was observed.</summary>
    public long FirstPropagationRecordNumber { get; init; } = RecordNumber;

    /// <summary>UTC timestamp of the record that confirmed the handling decision.</summary>
    public DateTime DecisionTime { get; init; } = EventTime;
}

/// <summary>Bookmark identity only. Payloads are never exposed.</summary>
public sealed record BookmarkResumedEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    string? BookmarkName, ActivityInfo Owner) : WorkflowEvent(Run, EventTime, RecordNumber);

/// <summary>Cancellation of a child, or of the root if Parent is null.</summary>
public sealed record CancelRequestedEvent(RunContext Run, DateTime EventTime, long RecordNumber,
    ActivityInfo Activity, ActivityInfo? Parent) : WorkflowEvent(Run, EventTime, RecordNumber);
