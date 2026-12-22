namespace Super.Extensions;

/// <summary>Typed equivalent of the activity record state. Unknown keeps future string values readable.</summary>
public enum ActivityState
{
    /// <summary>Unrecognized state. The original state string remains available.</summary>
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
