using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Http.Activities.ViewModels;

internal static class HttpDesigner
{
    internal static void Initialize(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }

    internal static void Dropdown<T>(DesignProperty<T> property) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value.ToString())
            .WithData(Enum.GetValues<T>()));
    }
}
