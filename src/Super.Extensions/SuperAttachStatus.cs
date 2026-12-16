namespace Super.Extensions;

/// <summary>How the last attach of Super to a running workflow went.</summary>
public enum SuperAttachState
{
    /// <summary>The dispatcher is attached and activity events flow to the extensions.</summary>
    Attached,

    /// <summary>The dispatcher is attached, but something may stop events from arriving; see the reason.</summary>
    Degraded,

    /// <summary>The dispatcher is not attached, so no extension receives events in this run.</summary>
    Failed,
}

/// <summary>
/// Outcome of the last <see cref="SuperInitialize"/> run, kept in <see cref="SuperRuntime.AttachStatus"/>
/// so diagnostics can report it.
/// </summary>
/// <param name="State">Attached, Degraded or Failed.</param>
/// <param name="Step">What Super was doing when it failed or degraded, for example "find the tracking provider".</param>
/// <param name="Member">The runtime member involved, for example "WorkflowInstance._trackingProvider".</param>
/// <param name="Reason">A readable explanation, including the runtime fingerprint for a failure.</param>
public sealed record SuperAttachStatus(SuperAttachState State, string? Step = null, string? Member = null, string? Reason = null);
