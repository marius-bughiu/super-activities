using System.Runtime.Serialization;

namespace Super.Extensions;

/// <summary>How the tracking participant entered the workflow instance.</summary>
public enum SuperAttachPath
{
    /// <summary>A default extension supplied by Super Initialize at metadata time.</summary>
    Provider,
    /// <summary>A host registration such as UseSuperExtensions.</summary>
    Host,
    /// <summary>The compatibility hook attached to a running workflow.</summary>
    Reflection,
    /// <summary>C# code that reports its own run with <see cref="SuperCode"/>.</summary>
    Code,
}

/// <summary>How attaching Super to a workflow run went.</summary>
public enum SuperAttachState
{
    /// <summary>The dispatcher is attached and activity events flow to the extensions.</summary>
    Attached,

    /// <summary>The dispatcher is not attached, so no extension receives events in this run.</summary>
    Failed,

    /// <summary>Tracking was intentionally disabled by the process or machine configuration.</summary>
    Disabled,
}

/// <summary>
/// Outcome of a <see cref="SuperInitialize"/> run, available through
/// <see cref="SuperExtensions.GetAttachStatus(System.Guid)"/> so diagnostics can report it.
/// </summary>
/// <param name="State">Attached, Failed or Disabled.</param>
/// <param name="Step">What Super was doing when it failed, for example "find the tracking provider".</param>
/// <param name="Member">The runtime member involved, for example "WorkflowInstance._trackingProvider".</param>
/// <param name="Reason">A readable explanation, including the runtime fingerprint.</param>
[DataContract]
public sealed record SuperAttachStatus(
    [property: DataMember] SuperAttachState State,
    [property: DataMember] string? Step = null,
    [property: DataMember] string? Member = null,
    [property: DataMember] string? Reason = null)
{
    /// <summary>The selected path, if known. Preserves the original constructor and deconstruction.</summary>
    [DataMember]
    public SuperAttachPath? Path { get; init; }
}
