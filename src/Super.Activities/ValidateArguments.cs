using System.Activities;
using System.Activities.Validation;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace Super.Activities;

/// <summary>
/// Checks arguments and variables of the workflow against rules. Collects every problem before it raises
/// one business exception or returns the list.
/// </summary>
[DisplayName("Validate Arguments")]
[Description("Checks workflow arguments against rules. Finds every problem and raises one business exception or returns a list.")]
public sealed class ValidateArguments : CodeActivity
{
    internal const string RulesDescription = "Name of each argument or variable to check with its rules, such as required; number 0..100. Separate rules with semicolons.";
    internal const string CultureDescription = "Culture for numbers and dates in text values, such as de-DE. Empty uses the invariant culture. Rules always use a decimal point and ISO dates.";
    internal const string ThrowOnInvalidDescription = "Raise one UiPath business rule exception that lists the problems. Turn this off to continue and check Is Valid instead.";
    internal const string IncludeRejectedValuesDescription = "Add the shortened rejected values to the messages. Robot and Orchestrator logs can store that text. Leave this off for sensitive values.";
    internal const string IsValidDescription = "True if no problem was found.";
    internal const string ErrorsDescription = "Every problem with its field, rule and message. Also set before the exception is raised.";
    private const string Name = "Validate Arguments";

    /// <summary>Creates a validation step that raises one exception for invalid values.</summary>
    public ValidateArguments() => DisplayName = Name;

    /// <summary>Names of arguments and variables in scope with the rules for their values.</summary>
    [Description(RulesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument<string>> Rules { get; set => field = value ?? new(); } = new();

    /// <summary>Culture of text values. Empty uses the invariant culture.</summary>
    [Description(CultureDescription)]
    public InArgument<string> Culture { get; set; } = new();

    /// <summary>Raise one exception if a value is invalid. Defaults to true.</summary>
    [Description(ThrowOnInvalidDescription)]
    public InArgument<bool> ThrowOnInvalid { get; set; } = true;

    /// <summary>Add rejected values to the messages. Defaults to false because messages reach logs and queue items.</summary>
    [Description(IncludeRejectedValuesDescription)]
    public InArgument<bool> IncludeRejectedValues { get; set; } = false;

    /// <summary>Whether every value satisfies its rules.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>Every problem in the order of <see cref="Rules"/>, or an empty array.</summary>
    [Description(ErrorsDescription)]
    public OutArgument<DataValidationError[]> Errors { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        RuleGrid.Register(metadata, this, Rules, table: false);
        // Studio can validate a step outside its workflow, where no name is known. Do not block that.
        foreach (var name in Rules.Keys.Where(name => !IsInScope(metadata.Environment, name)))
            metadata.AddValidationError(new ValidationError(RuleGrid.NotInScope(name), isWarning: true, nameof(Rules)));
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        // The arguments and variables that an expression in this place could use.
        var scope = context.DataContext;
        var names = scope.GetProperties();
        PropertyDescriptor? Find(string name) => names.Find(name, ignoreCase: false) ?? names.Find(name, ignoreCase: true);

        var (fields, reader) = RuleGrid.Read(context, Name, Rules, Culture, table: false, name => Find(name) != null);
        var includeValues = IncludeRejectedValues?.Get(context) == true;
        var errors = new List<DataValidationError>();
        foreach (var field in fields)
        {
            var value = Find(field.Field)!.GetValue(scope);
            errors.AddRange(field.Check(value, reader).Select(problem =>
                new DataValidationError(field.Field, null, problem.Rule, ValidationReport.Message(problem.Message, includeValues, value))));
        }
        IsValid?.Set(context, errors.Count == 0);
        Errors?.Set(context, errors.ToArray());
        if (errors.Count > 0 && StepSettings.IsOn(context, ThrowOnInvalid)) throw ValidationReport.Failure(Name, errors);
    }

    private static bool IsInScope(LocationReferenceEnvironment? environment, string name)
    {
        for (; environment != null; environment = environment.Parent)
        {
            if (environment.GetLocationReferences().Any(reference => string.Equals(reference.Name, name, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }
}
