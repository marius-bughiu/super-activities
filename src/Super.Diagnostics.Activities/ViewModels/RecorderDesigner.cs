using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Diagnostics.Activities.ViewModels;

internal static class RecorderDesigner
{
    internal static void Initialize(DesignProperty displayName, DesignProperty<string> note,
        string setup = "Set `SUPER_FLIGHT_RECORDER=true` before the job starts.")
    {
        DescribeName(displayName);
        ShowNote(note, setup + " On **Super Initialize**, " +
            "select **Run lifecycle** (Lifecycle) and **Activity faults** (Faults) under **Additional events**.");
    }

    internal static void ShowNote(DesignProperty<string> note, string text)
    {
        note.OrderIndex = 0;
        note.IsVisible = true;
        note.Widget = new TextBlockWidget { Level = TextBlockWidgetLevel.Info, Multiline = true };
        note.Value = text;
    }

    internal static void DescribeName(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
