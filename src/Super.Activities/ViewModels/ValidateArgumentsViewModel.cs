using System.Activities;
using System.Activities.DesignViewModels;
using static Super.Activities.ViewModels.ScopeDesign;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for the argument rules and the validation result.</summary>
public sealed class ValidateArgumentsViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateArgumentsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateArguments.Rules"/>
    public DesignProperty<Dictionary<string, InArgument<string>>> Rules { get; set; } = new();
    /// <inheritdoc cref="ValidateArguments.Culture"/>
    public DesignInArgument<string> Culture { get; set; } = new();
    /// <inheritdoc cref="ValidateArguments.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();
    /// <inheritdoc cref="ValidateArguments.IncludeRejectedValues"/>
    public DesignInArgument<bool> IncludeRejectedValues { get; set; } = new();
    /// <inheritdoc cref="ValidateArguments.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();
    /// <inheritdoc cref="ValidateArguments.Errors"/>
    public DesignOutArgument<DataValidationError[]> Errors { get; set; } = new();

    /// <summary>Configures the rules table and the property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this validation step in the workflow.";

        ValidationDesign.ConfigureRules(Rules, 0, "Argument or variable", ValidateArguments.RulesDescription);
        Configure(Culture, 1, "Culture", ValidateArguments.CultureDescription);
        Configure(ThrowOnInvalid, 2, "Throw on invalid", ValidateArguments.ThrowOnInvalidDescription);
        Configure(IncludeRejectedValues, 3, "Include rejected values", ValidateArguments.IncludeRejectedValuesDescription);
        Configure(IsValid, 4, "Is valid", ValidateArguments.IsValidDescription);
        Configure(Errors, 5, "Errors", ValidateArguments.ErrorsDescription);
    }
}
