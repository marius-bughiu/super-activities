namespace Super.Extensions;

/// <summary>How attaching Super to a workflow run went.</summary>
public enum SuperAttachState
{
    /// <summary>The dispatcher is attached and activity events flow to the extensions.</summary>
    Attached,

    /// <summary>The dispatcher is not attached, so no extension receives events in this run.</summary>
    Failed,
}

/// <summary>
/// Outcome of a <see cref="SuperInitialize"/> run, kept in <see cref="SuperRuntime.AttachStatus"/> and
/// <see cref="SuperRuntime.GetAttachStatus(System.Guid)"/> so diagnostics can report it.
/// </summary>
/// <param name="State">Attached or Failed.</param>
/// <param name="Step">What Super was doing when it failed, for example "find the tracking provider".</param>
/// <param name="Member">The runtime member involved, for example "WorkflowInstance._trackingProvider".</param>
/// <param name="Reason">A readable explanation, including the runtime fingerprint.</param>
public sealed record SuperAttachStatus(SuperAttachState State, string? Step = null, string? Member = null, string? Reason = null);
