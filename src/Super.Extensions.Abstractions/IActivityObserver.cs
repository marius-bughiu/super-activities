using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

/// <summary>Records and optional details requested once when an observer is registered.</summary>
[Flags, Experimental("SUPEREXP001")]
public enum ObserverCapabilities
{
    /// <summary>No callbacks.</summary>
    None = 0,
    /// <summary>Observe activity starts and terminal records.</summary>
    Activities = 1,
    /// <summary>Observe workflow lifecycle records.</summary>
    Lifecycle = 2,
    /// <summary>Request parent and depth details for activity records.</summary>
    Hierarchy = 4,
    /// <summary>Request filtered, formatted arguments for activity records when permitted by the run.</summary>
    Arguments = 8,
}

/// <summary>
/// A per-run observer. Callbacks are synchronous and can follow the activity body. Keep work
/// short and pass only approved string snapshots to a background sink.
/// </summary>
[Experimental("SUPEREXP001")]
public interface IActivityObserver
{
    /// <summary>Stable name, unique among the extensions in this run.</summary>
    string Name { get; }
    /// <summary>Lower values run first. Ties follow registration order. Legacy extensions use zero.</summary>
    int Order => 0;
    /// <summary>Which callbacks and details to request at registration.</summary>
    ObserverCapabilities Capabilities => ObserverCapabilities.Activities;
    /// <summary>Called for an activity's Executing record.</summary>
    void OnActivityStarted(ActivityObservation activity) { }
    /// <summary>Called for a terminal record, including faults and cancellation.</summary>
    void OnActivityClosed(ActivityObservation activity) { }
    /// <summary>Called for a selected workflow lifecycle record.</summary>
    void OnRun(RunObservation observation) { }
}

/// <summary>
/// Activity identity, original UTC time and run-local sequence number. The runtime honors
/// activity emission rules before dispatch. Duration requires a matching start. Arguments
/// contain only strings, and are empty unless the observer and run both permit capture.
/// </summary>
[Experimental("SUPEREXP001")]
public sealed record ActivityObservation(IRunContext Run, DateTime EventTime, long RecordNumber,
    string Id, string InstanceId, string TypeName, string DisplayName, ActivityState State, string RawState,
    bool IsRoot, TimeSpan? Duration, string? ParentInstanceId, int? Depth, string? Milestone,
    IReadOnlyDictionary<string, string> Arguments);

/// <summary>Workflow lifecycle stage reported by the runtime.</summary>
[Experimental("SUPEREXP001")]
public enum RunStage
{
    /// <summary>Initial start. Loading an existing workflow does not repeat it.</summary>
    Started,
    /// <summary>Persistence was requested. The store write can still fail.</summary>
    Persisted,
    /// <summary>Unload was requested. The store write can still fail.</summary>
    Unloaded,
    /// <summary>The workflow resumed.</summary>
    Resumed,
    /// <summary>The workflow ended with an outcome.</summary>
    Completed,
}

/// <summary>A lifecycle record with its original UTC time. Only completion has an outcome.</summary>
[Experimental("SUPEREXP001")]
public sealed record RunObservation(IRunContext Run, DateTime EventTime, long RecordNumber,
    RunStage Stage, RunOutcome? Outcome);
