using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="GetSuperStatus"/>.</summary>
public sealed class GetSuperStatusViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetSuperStatusViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetSuperStatus.Status"/>
    public DesignOutArgument<SuperStatus> Status { get; set; } = new();

    /// <summary>Shows the optional status output on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Status.DisplayName = "Status";
        Status.Tooltip = GetSuperStatus.StatusDescription;
        Status.IsPrincipal = true;
    }
}
