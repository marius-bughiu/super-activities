using System.Activities.DesignViewModels;

namespace Super.Testing.Activities.ViewModels;

internal static class TestingDesigner
{
    internal static void Name(DesignProperty displayName)
    {
        displayName.DisplayName = "Display name";
        displayName.Tooltip = "Name of this step in the workflow and in the job log.";
    }

    /// <summary>A required input is always shown on the activity card.</summary>
    internal static void Configure(DesignProperty property, int order, string label, string description, bool required = false, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsRequired = required;
        property.IsPrincipal = required || principal;
    }
}
