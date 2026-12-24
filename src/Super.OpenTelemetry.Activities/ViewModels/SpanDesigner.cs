using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.OpenTelemetry.Activities.ViewModels;

internal static class SpanDesigner
{
    internal static void DescribeName(DesignProperty displayName, bool span = false)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = span ? "Name of this step in the workflow. The span uses it if Name is empty."
            : "Name of this step in the workflow. The step has no span of its own.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description, bool required = false,
        bool principal = true)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsRequired = required;
        property.IsPrincipal = principal;
    }

    internal static void Rows(DesignProperty<Dictionary<string, InArgument>> property) => property.Widget = new DefaultWidget
    {
        Type = ViewModelWidgetType.Dictionary,
        Metadata = new()
        {
            [WidgetMetadataConstants.DictionaryCt.WindowTitle] = "Attributes",
            [WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle] = "Name",
            [WidgetMetadataConstants.DictionaryCt.ColumnValueTitle] = "Value"
        }
    };

    internal static void Choices<T>(DesignProperty<T> property) where T : struct, Enum
    {
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source.WithId(static value => value.ToString())
            .WithLabel(static value => value.ToString()).WithData(Enum.GetValues<T>()));
    }
}
