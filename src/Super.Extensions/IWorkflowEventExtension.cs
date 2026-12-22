using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>Optional records in addition to the activity callbacks on <see cref="IActivityExtension"/>.</summary>
[Flags]
public enum WorkflowEvents
{
    None = 0,
    Lifecycle = 1,
    Faults = 2,
    Hierarchy = 4,
    Bookmarks = 8,
    Cancellation = 16,
    All = Lifecycle | Faults | Hierarchy | Bookmarks | Cancellation
}

/// <summary>Typed equivalent of the activity record state. Unknown keeps future string values readable.</summary>
public enum ActivityState { Unknown, Executing, Closed, Faulted, Canceled }

public enum RunOutcome { Closed, Faulted, Canceled, Aborted, Terminated }

public enum FaultKind { System, Business }

/// <summary>
/// Optional workflow-wide observations. AppliesTo filters the original activity callbacks only.
/// For project discovery, declare these categories in <see cref="SuperInitialize.AdditionalEvents"/>
/// so the runtime can select records before the first activity runs.
/// </summary>
public interface IWorkflowEventExtension : IActivityExtension
{
    /// <summary>Read when registering the extension. Keep this value stable for the run.</summary>
    WorkflowEvents Subscriptions { get; }

    void OnRunStarted(WorkflowEvent context) { }
    void OnRunCompleted(RunCompletedEvent context) { }

    /// <summary>The runtime requested persistence. The store write can still fail.</summary>
    void OnPersisted(WorkflowEvent context) { }
    /// <summary>The runtime requested unload. The store write can still fail.</summary>
    void OnUnloaded(WorkflowEvent context) { }
    void OnResumed(WorkflowEvent context) { }
    void OnActivityScheduled(ActivityScheduledEvent context) { }
    void OnActivityFaulted(ActivityFaultEvent context) { }
    void OnBookmarkResumed(BookmarkResumedEvent context) { }
    void OnCancelRequested(CancelRequestedEvent context) { }
}

/// <summary>
/// UTC event time and the sequence number of the runtime record that triggered delivery.
/// Several callbacks can share a record number when one record resolves multiple events.
/// </summary>
public record WorkflowEvent(RunContext Run, DateTime EventTime, long RecordNumber);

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
