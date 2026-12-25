using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.Siem.Activities.ViewModels;

internal static class SecurityDesigner
{
    internal static void Initialize(DesignProperty displayName, DesignProperty<string> note, string? more = null) => ShowNote(displayName, note,
        "Security events stay off until the machine's operator sets `SUPER_SIEM_ENABLED=true` and a destination. " +
        "On **Super Initialize**, select **Run lifecycle** (Lifecycle) and **Activity faults** (Faults) under **Additional events**." + (more == null ? "" : " " + more));

    internal static void ShowNote(DesignProperty displayName, DesignProperty<string> note, string text)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        note.OrderIndex = 0;
        note.IsVisible = true;
        note.Widget = new TextBlockWidget { Level = TextBlockWidgetLevel.Info, Multiline = true };
        note.Value = text;
    }

    // The same rows as in Track Event.
    internal static void ShowRows(DesignProperty<Dictionary<string, InArgument>> property) => property.Widget = new DefaultWidget
    {
        Type = ViewModelWidgetType.Dictionary,
        Metadata = new()
        {
            [WidgetMetadataConstants.DictionaryCt.WindowTitle] = property.DisplayName,
            [WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle] = "Key",
            [WidgetMetadataConstants.DictionaryCt.ColumnValueTitle] = "Value"
        }
    };

    internal static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
