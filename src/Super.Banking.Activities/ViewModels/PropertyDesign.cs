using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Banking.Activities.ViewModels;

internal static class PropertyDesign
{
    internal static void Label(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description, bool principal = false, bool required = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal || required;
        property.IsRequired = required;
    }

    internal static void Choose<T>(DesignProperty<T> property) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(static source => source
            .WithId(static value => value.ToString())
            .WithLabel(static value => value.ToString())
            .WithData(Enum.GetValues<T>()));
    }
}
