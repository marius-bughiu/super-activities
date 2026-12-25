using System.Activities;
using System.ComponentModel;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>Reads when the jobs of a folder were created, started and ended, without their arguments.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads when the jobs of a folder were created, started and ended as security events.")]
public sealed class ReadJobEvents : ReadEventsActivity
{
    private const string DefaultDisplayName = "Read Job Events";

    /// <summary>Creates a Read Job Events activity.</summary>
    public ReadJobEvents() => DisplayName = DefaultDisplayName;

    /// <summary>Path, key or numeric ID of the folder with the jobs. Subfolders are not included.</summary>
    [RequiredArgument]
    [Description(FolderDescription)]
    public InArgument<string> FolderPath { get; set; } = new();

    private protected override (OrchestratorEventSource, OrchestratorFolder?, string?) Describe(ActivityContext context) =>
        (OrchestratorEventSource.Jobs, Folder(Text(FolderPath, context), "with the jobs"), null);
}
