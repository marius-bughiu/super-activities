using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.CodingAgents.Activities.ViewModels;

/// <summary>What the designers of the coding agent activities share.</summary>
public abstract class CodingAgentViewModel : DesignPropertiesViewModel
{
    private protected CodingAgentViewModel(IDesignServices services) : base(services) { }

    /// <summary>Configures the name of the activity.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow, in errors and in audit records.";
    }

    private protected static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }

    private protected static void Choose<T>(DesignProperty<T> property, Func<T, string> label) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(label)
            .WithData(Enum.GetValues<T>()));
    }
}
