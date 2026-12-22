namespace Super.Extensions;

/// <summary>
/// Super could not attach to the running workflow. <see cref="SuperInitialize"/> throws it only when the
/// project setting "Fail the job if Super can't attach" is on; otherwise the workflow continues without
/// extensions and one warning is logged. A Try Catch around Super Initialize can catch it.
/// </summary>
public sealed class SuperAttachException : InvalidOperationException
{
    /// <summary>Identifies the failed attachment step and optional runtime member and cause.</summary>
    public SuperAttachException(string step, string? member, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Step = step;
        Member = member;
    }

    /// <summary>What Super was doing, for example "find the tracking provider".</summary>
    public string Step { get; }

    /// <summary>The runtime member that was missing or failed, for example "WorkflowInstance._trackingProvider".</summary>
    public string? Member { get; }
}
