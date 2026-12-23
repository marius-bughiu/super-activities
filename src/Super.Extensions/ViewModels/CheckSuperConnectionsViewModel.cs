using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="CheckSuperConnections"/>.</summary>
public sealed class CheckSuperConnectionsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CheckSuperConnectionsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CheckSuperConnections.Status"/>
    public DesignOutArgument<SuperStatus> Status { get; set; } = new();

    /// <summary>Shows the optional connectivity result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Status.DisplayName = "Status";
        Status.Tooltip = CheckSuperConnections.StatusDescription;
        Status.IsPrincipal = true;
    }
}
