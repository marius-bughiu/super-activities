using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Collections.ObjectModel;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="SuperScope"/>.</summary>
public sealed class SuperScopeViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SuperScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SuperScope.Activities"/>
    public DesignProperty<Collection<Activity>> Activities { get; set; } = new();

    /// <summary>Shows the ordered child activities on the scope card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this scope in the workflow and in activity telemetry.";
        Activities.DisplayName = "Activities";
        Activities.Tooltip = SuperScope.ActivitiesDescription;
        Activities.IsPrincipal = true;
        Activities.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
    }
}
