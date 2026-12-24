using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.DataProtection.Activities.ViewModels;

internal static class DataProtectionDesigner
{
    internal static void Initialize(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = false, bool required = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal || required;
        property.IsRequired = required;
    }
}
