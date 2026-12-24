using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>Reads the current job's provenance and optionally compares its loaded assemblies with a Super CLI inventory.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads the job's package and loaded assemblies as JSON. Optionally compares the assemblies with an expected inventory.")]
public sealed class GetJobProvenance : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get Job Provenance";
    internal const string ExpectedSbomDescription = "Optional JSON text from super sbom, up to 8 MiB. Supply the contents of a CycloneDX 1.6, CycloneDX 1.7 or SPDX 2.3 report.";
    internal const string RecordDescription = "Optional String variable for the versioned JSON snapshot of this job and any inventory differences.";

    /// <summary>Creates a query for the active job collector.</summary>
    public GetJobProvenance() => DisplayName = DefaultDisplayName;

    /// <summary>Optional inline Super CLI SBOM JSON. The activity does not open a file or URL.</summary>
    [Description(ExpectedSbomDescription)]
    public InArgument<string>? ExpectedSbom { get; set; } = new();

    /// <summary>Detached snapshot including the package and assemblies observed at the time of the query.</summary>
    [Description(RecordDescription)]
    public OutArgument<string>? Record { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Compares any expected inventory even when the output is unbound.</summary>
    /// <exception cref="InvalidOperationException">No job provenance collector is active.</exception>
    /// <exception cref="FormatException">The supplied inventory is invalid or unsupported.</exception>
    protected override void Execute(CodeActivityContext context)
    {
        string snapshot = ProvenanceSession.Snapshot(context, ExpectedSbom?.Get(context));
        Record?.Set(context, snapshot);
    }
}
