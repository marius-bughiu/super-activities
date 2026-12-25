using System.Activities.DesignViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ForwardOrchestratorEvents"/>.</summary>
public sealed class ForwardOrchestratorEventsViewModel : OrchestratorEventViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ForwardOrchestratorEventsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ForwardOrchestratorEvents.Source"/>
    public DesignProperty<OrchestratorEventSource> Source { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.FolderPath"/>
    public DesignInArgument<string> FolderPath { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.Organization"/>
    public DesignInArgument<string> Organization { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.CheckpointAsset"/>
    public DesignInArgument<string> CheckpointAsset { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.CheckpointFolder"/>
    public DesignInArgument<string> CheckpointFolder { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.CheckpointScope"/>
    public DesignInArgument<string> CheckpointScope { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.Start"/>
    public DesignInArgument<DateTimeOffset> Start { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.OverlapMinutes"/>
    public DesignInArgument<int> OverlapMinutes { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.ForwardedCount"/>
    public DesignOutArgument<int> ForwardedCount { get; set; } = new();
    /// <inheritdoc cref="ForwardOrchestratorEvents.Completed"/>
    public DesignOutArgument<bool> Completed { get; set; } = new();

    /// <summary>Configures the source, the checkpoint and the results.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Initialize(DisplayName, Note, "Use a trigger that never runs two jobs at the same time.");
        SecurityDesigner.Configure(Source, 1, "Source", ForwardOrchestratorEvents.SourceDescription, principal: true);
        Choose(Source, Enum.GetValues<OrchestratorEventSource>());
        SecurityDesigner.Configure(FolderPath, 2, "Folder", ForwardOrchestratorEvents.JobFolderDescription, principal: true);
        SecurityDesigner.Configure(CheckpointAsset, 3, "Checkpoint Asset", ForwardOrchestratorEvents.CheckpointDescription, principal: true);
        CheckpointAsset.IsRequired = true;
        SecurityDesigner.Configure(CheckpointFolder, 4, "Checkpoint Folder", ForwardOrchestratorEvents.CheckpointFolderDescription, principal: true);
        CheckpointFolder.IsRequired = true;
        SecurityDesigner.Configure(Organization, 10, "Organization", OrchestratorEventActivity.OrganizationDescription);
        SecurityDesigner.Configure(Start, 11, "Start", ForwardOrchestratorEvents.StartDescription);
        SecurityDesigner.Configure(OverlapMinutes, 12, "Overlap Minutes", ForwardOrchestratorEvents.OverlapDescription);
        SecurityDesigner.Configure(CheckpointScope, 23, "Checkpoint Scope", ForwardOrchestratorEvents.CheckpointScopeDescription);
        SecurityDesigner.Configure(ForwardedCount, 30, "Forwarded Count", ForwardOrchestratorEvents.ForwardedDescription);
        SecurityDesigner.Configure(Completed, 31, "Completed", ForwardOrchestratorEvents.CompletedDescription);
    }
}
