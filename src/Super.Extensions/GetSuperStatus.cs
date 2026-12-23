using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>Reads a snapshot of Super diagnostics without starting or retrying workflow tracking.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads the current workflow's attach status, loaded extensions and delivery counters.")]
public sealed class GetSuperStatus : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get Super Status";
    internal const string StatusDescription = "Optional SuperStatus variable for this workflow's diagnostics at the time of the read.";

    /// <summary>Creates a status query with an optional output.</summary>
    public GetSuperStatus() => DisplayName = DefaultDisplayName;

    /// <summary>Snapshot of the current run. Attach is null before Super Initialize runs.</summary>
    [Description(StatusDescription)]
    public OutArgument<SuperStatus>? Status { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Writes the snapshot to the bound workflow variable.</summary>
    protected override void Execute(CodeActivityContext context) =>
        Status?.Set(context, SuperExtensions.StatusForRun(context));
}
