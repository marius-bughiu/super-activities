using System.Activities.DesignViewModels;

namespace Super.Json.Activities.ViewModels;

internal static class PropertyDesign
{
    internal static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }

    // Shows the property on the activity card.
    internal static void ConfigureRequired(DesignProperty property, int order, string label, string description)
    {
        Configure(property, order, label, description);
        property.IsRequired = true;
        property.IsPrincipal = true;
    }
}
