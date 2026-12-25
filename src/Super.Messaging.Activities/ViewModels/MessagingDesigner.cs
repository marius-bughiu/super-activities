using System.Activities.DesignViewModels;

namespace Super.Messaging.Activities.ViewModels;

internal static class MessagingDesigner
{
    internal static void Initialize(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow. Keep the Private: prefix so that UiPath leaves its values out of Verbose logs.";
    }

    internal static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = false, bool required = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
        property.IsRequired = required;
    }
}
