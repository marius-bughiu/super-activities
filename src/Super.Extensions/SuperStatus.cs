using System.Activities;
using System.Collections.ObjectModel;
using System.Runtime.Serialization;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>
/// Optional identity for a host-supplied extension whose sink already exists before
/// Super Initialize runs. Discovered pipelines register their diagnostic names at creation.
/// </summary>
public interface ISinkExtension
{
    /// <summary>A fixed public sink label matching <see cref="SinkOptions.DiagnosticName"/>, or null when inactive.</summary>
    string? SinkName { get; }

    /// <summary>
    /// Register the actual delivery address with <see cref="OutboundHttp.RegisterSink"/> for
    /// this check. Called only on active extensions before Check Super Connections starts.
    /// Register synchronously using the current <see cref="SinkName"/> and the transport
    /// that owns the sender. Leave empty for a non-HTTP destination.
    /// </summary>
    void RegisterConnectivity(IActivitiesSettingsReader settings) { }
}

/// <summary>
/// Detached diagnostic snapshot for the current workflow activation. Contains no executor,
/// workflow definition, exception messages or configuration values.
/// </summary>
[DataContract]
[KnownType(typeof(ReadOnlyCollection<string>))]
[KnownType(typeof(ReadOnlyCollection<SuperSinkStatus>))]
[KnownType(typeof(string[]))]
[KnownType(typeof(SuperSinkStatus[]))]
public sealed class SuperStatus
{
    internal SuperStatus() { }

    /// <summary>Latest initialization result, or null before the first attempt. The reason is omitted.</summary>
    [DataMember]
    public SuperAttachStatus? Attach { get; internal init; }
    /// <summary>Whether the active binding stopped after an invalid setting, denied policy or failed lookup.</summary>
    [DataMember]
    public bool ConfigurationFailed { get; internal init; }
    /// <summary>Workflow engine, .NET, OS and Super versions.</summary>
    [DataMember]
    public string RuntimeFingerprint { get; private init; } = SuperAttacher.RuntimeFingerprint();
    /// <summary>Loaded extension implementation types in registration order.</summary>
    [DataMember]
    public IReadOnlyList<string> Extensions { get; internal init; } = Array.Empty<string>();
    /// <summary>Current delivery counters grouped by public sink name.</summary>
    [DataMember]
    public IReadOnlyList<SuperSinkStatus> Sinks { get; internal init; } = Array.Empty<SuperSinkStatus>();
    /// <summary>Distinct source kinds used by this binding. Contains neither keys nor values.</summary>
    [DataMember]
    public IReadOnlyList<string> ConfigurationSources { get; internal init; } = Array.Empty<string>();
    /// <summary>Public identifier of the active redaction policy when bound.</summary>
    [DataMember]
    public string? RedactionPolicyId { get; internal init; }
    /// <summary>ID of the operator's signed policy that applies to this run. Null without one.</summary>
    [DataMember]
    public string? PolicyId { get; internal init; }
    /// <summary>Version number of that policy.</summary>
    [DataMember]
    public long? PolicyVersion { get; internal init; }
    /// <summary>SHA-256 of the policy file that its author signed, in lowercase hexadecimal.</summary>
    [DataMember]
    public string? PolicySha256 { get; internal init; }
    /// <summary>
    /// Why the run has no current policy, such as <c>bad_signature</c> or <c>timeout</c>. Null if the policy is current or
    /// the operator named none. With a policy ID, a cached copy applies.
    /// </summary>
    [DataMember]
    public string? PolicyProblem { get; internal init; }
    /// <summary>Implementation types disabled by this dispatcher's circuit breakers.</summary>
    [DataMember]
    public IReadOnlyList<string> DisabledExtensions { get; internal init; } = Array.Empty<string>();
    /// <summary>Total extension callback failures, including failures after warnings were suppressed.</summary>
    [DataMember]
    public long ExtensionErrors { get; internal init; }
    /// <summary>Failures in the dispatcher itself.</summary>
    [DataMember]
    public long DispatcherErrors { get; internal init; }
    /// <summary>Activity state records without a match in the tracked definition tree.</summary>
    [DataMember]
    public long UnmappedActivities { get; internal init; }
    /// <summary>Automatic activity selection counters at the time of this snapshot.</summary>
    [DataMember]
    public ActivityVolumeStatistics Volume { get; internal init; } = new();
}

public static partial class SuperExtensions
{
    /// <summary>
    /// Read the current workflow's status without starting tracking, opening a connection or
    /// resolving settings. Before initialization the attach outcome is absent.
    /// </summary>
    public static SuperStatus StatusForRun(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dispatcher = context.GetExtension<ExtensionDispatchTrackingParticipant>();
        var state = dispatcher?.HostConfiguration
            ?? context.GetExtension<RunConfigurationState>();
        if (state == null)
        {
            // Read only. StateFor would create a binding and AttachKey can stop
            // an unconfirmed provider. Neither is appropriate for a status query.
            try
            {
                if (dispatcher == null || !FallbackStates.TryGetValue(dispatcher, out state))
                    FallbackStates.TryGetValue(LiveExecutionHook.GetHost(context), out state);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        }
        return state?.Health.Snapshot(state.Binding) ?? new();
    }

    /// <summary>The current binding's status in a synchronous extension callback, or null outside a binding.</summary>
    public static SuperStatus? CurrentStatus =>
        RuntimeScope.Settings is RunConfiguration run ? run.Health.Snapshot(run) : null;
}
