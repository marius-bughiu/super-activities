using System.Activities.DesignViewModels;

namespace Super.Calendar.Activities.ViewModels;

internal static class CalendarDesigner
{
    internal static void Initialize(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = true, bool required = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
        property.IsRequired = required;
    }
}
