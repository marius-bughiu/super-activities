using System.Activities;
using System.Activities.DesignViewModels;
using System.Data;
using static Super.Activities.ViewModels.ScopeDesign;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for the table, its column rules and the separated rows.</summary>
public sealed class ValidateDataTableViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateDataTableViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateDataTable.DataTable"/>
    public DesignInArgument<DataTable> DataTable { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.Rules"/>
    public DesignProperty<Dictionary<string, InArgument<string>>> Rules { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.AllowExtraColumns"/>
    public DesignInArgument<bool> AllowExtraColumns { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.Culture"/>
    public DesignInArgument<string> Culture { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.IncludeRejectedValues"/>
    public DesignInArgument<bool> IncludeRejectedValues { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.Errors"/>
    public DesignOutArgument<DataValidationError[]> Errors { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.ValidRows"/>
    public DesignOutArgument<DataTable> ValidRows { get; set; } = new();
    /// <inheritdoc cref="ValidateDataTable.ErrorRows"/>
    public DesignOutArgument<DataTable> ErrorRows { get; set; } = new();

    /// <summary>Configures the table input, the rules table and the property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this validation step in the workflow.";

        Configure(DataTable, 0, "Data table", ValidateDataTable.DataTableDescription);
        DataTable.IsRequired = true;
        DataTable.IsPrincipal = true;
        ValidationDesign.ConfigureRules(Rules, 1, "Column", ValidateDataTable.RulesDescription);
        Configure(AllowExtraColumns, 2, "Allow extra columns", ValidateDataTable.AllowExtraColumnsDescription);
        Configure(Culture, 3, "Culture", ValidateArguments.CultureDescription);
        Configure(ThrowOnInvalid, 4, "Throw on invalid", ValidateArguments.ThrowOnInvalidDescription);
        Configure(IncludeRejectedValues, 5, "Include rejected values", ValidateDataTable.IncludeRejectedValuesDescription);
        Configure(IsValid, 6, "Is valid", ValidateArguments.IsValidDescription);
        Configure(Errors, 7, "Errors", ValidateDataTable.ErrorsDescription);
        Configure(ValidRows, 8, "Valid rows", ValidateDataTable.ValidRowsDescription);
        Configure(ErrorRows, 9, "Error rows", ValidateDataTable.ErrorRowsDescription);
    }
}
