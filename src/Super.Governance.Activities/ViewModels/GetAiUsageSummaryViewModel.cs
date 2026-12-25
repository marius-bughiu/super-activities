using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.Governance.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetAiUsageSummary"/>.</summary>
public sealed class GetAiUsageSummaryViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetAiUsageSummaryViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only note about what the numbers mean.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.FailIfBudgetUsedUp"/>
    public DesignProperty<bool> FailIfBudgetUsedUp { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.Calls"/>
    public DesignOutArgument<long> Calls { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.BudgetUsedUp"/>
    public DesignOutArgument<bool> BudgetUsedUp { get; set; } = new();

    /// <inheritdoc cref="GetAiUsageSummary.Available"/>
    public DesignOutArgument<bool> Available { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Note.OrderIndex = 0;
        Note.IsVisible = true;
        Note.Widget = new TextBlockWidget { Level = TextBlockWidgetLevel.Info, Multiline = true };
        Note.Value = "Place **Super Initialize** first in the workflow. The numbers are estimates by Super and not billing data.";
        Configure(FailIfBudgetUsedUp, 1, "Fail if a budget is used up", GetAiUsageSummary.FailDescription, principal: true);
        FailIfBudgetUsedUp.Widget = new DefaultWidget { Type = ViewModelWidgetType.Toggle };
        Configure(Json, 2, "JSON", GetAiUsageSummary.JsonDescription, principal: true);
        Configure(Table, 3, "Table", GetAiUsageSummary.TableDescription);
        Configure(Calls, 4, "Calls", GetAiUsageSummary.CallsDescription);
        Configure(BudgetUsedUp, 5, "Budget used up", GetAiUsageSummary.UsedUpDescription);
        Configure(Available, 6, "Available", GetAiUsageSummary.AvailableDescription);
    }

    private static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
