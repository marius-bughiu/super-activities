using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Activities.ViewModels;

// Gives the scopes that repeat a body the same editors and strategy choices in Studio.
internal static class ScopeDesign
{
    internal static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }

    // Shows the property on the scope itself.
    internal static void ConfigureEditor(DesignProperty property, int order, string label, string description, string widget)
    {
        Configure(property, order, label, description);
        property.IsPrincipal = true;
        property.Widget = new DefaultWidget { Type = widget };
    }

    internal static void ConfigureStrategy(DesignProperty<BackoffStrategy> property, int order)
    {
        Configure(property, order, "Strategy", RetryWithBackoff.StrategyDescription);
        property.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        property.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value == BackoffStrategy.DecorrelatedJitter ? "Decorrelated jitter" : value.ToString())
            .WithData(Enum.GetValues<BackoffStrategy>()));
    }
}
