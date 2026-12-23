using System.Activities;
using Super.Audit.Activities;
using Super.Extensions;

[assembly: SuperExtension(typeof(JobProvenanceExtension))]

namespace Super.Audit.Activities;

/// <summary>
/// Registers a provenance collector with Super Initialize. All mutable state belongs to
/// the dispatcher, so a self-hosted caller can share this registration across jobs.
/// </summary>
public sealed class JobProvenanceExtension : IStaticActivityFilter, IProvenanceSource
{
    /// <summary>The name used in the extension inventory.</summary>
    public string Name => "JobProvenance";

    /// <summary>The collector observes assembly loads. It never requests activity arguments.</summary>
    public bool AppliesTo(Activity activity) => false;

    IProvenanceSession IProvenanceSource.Start(ExtensionDispatchTrackingParticipant owner, RunContext run,
        JobInformation job, string? directory) => new ProvenanceSession(owner, run, job, directory);
}
