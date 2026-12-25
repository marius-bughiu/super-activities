using System.Activities.DesignViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadJobEvents"/>.</summary>
public sealed class ReadJobEventsViewModel : ReadEventsViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadJobEventsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadJobEvents.FolderPath"/>
    public DesignInArgument<string> FolderPath { get; set; } = new();

    /// <summary>Configures the folder.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Configure(FolderPath, 1, "Folder", OrchestratorEventActivity.FolderDescription, principal: true);
        FolderPath.IsRequired = true;
    }
}
