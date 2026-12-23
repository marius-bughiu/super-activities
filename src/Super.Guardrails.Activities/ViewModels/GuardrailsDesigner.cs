using System.Activities.DesignViewModels;

namespace Super.Guardrails.Activities.ViewModels;

internal static class GuardrailsDesigner
{
    internal static void Initialize(DesignProperty displayName, DesignProperty text, string description)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Configure(text, 0, "Text", description, principal: true);
        text.IsRequired = true;
    }

    internal static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
