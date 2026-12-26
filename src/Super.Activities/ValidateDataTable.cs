using System.Activities;
using System.ComponentModel;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace Super.Activities;

/// <summary>
/// Checks the columns and rows of a data table against rules. Collects every problem and separates valid
/// from invalid rows before it raises one business exception or returns the list.
/// </summary>
[DisplayName("Validate Data Table")]
[Description("Checks the columns and rows of a data table against rules and separates valid rows from rows with errors.")]
public sealed class ValidateDataTable : CodeActivity
{
    internal const string DataTableDescription = "Table to check, such as the output of Read Range or Read CSV. The activity does not change it.";
    internal const string RulesDescription = "Name of each expected column with its rules, such as required; number 0..100. Separate rules with semicolons.";
    internal const string AllowExtraColumnsDescription = "Accept columns that Rules does not list. Off by default, so each of them is reported.";
    internal const string IncludeRejectedValuesDescription = "Add the shortened rejected values and the names of extra columns to the messages. Robot and Orchestrator logs can store that text. Leave this off for sensitive values.";
    internal const string ErrorsDescription = "Every problem with its column, row, rule and message. Rows count from 1. Also set before the exception is raised.";
    internal const string ValidRowsDescription = "New table with the rows that passed, in their original order. Empty if a column is missing or extra.";
    internal const string ErrorRowsDescription = "New table with all other rows in their original order. Its added last column ValidationErrors explains the problems.";
    private const string Name = "Validate Data Table";

    /// <summary>Creates a validation step that raises one exception for an invalid table.</summary>
    public ValidateDataTable() => DisplayName = Name;

    /// <summary>The table to check. It is never changed.</summary>
    [RequiredArgument, Description(DataTableDescription)]
    public InArgument<DataTable> DataTable { get; set; } = new();

    /// <summary>Names of the expected columns with the rules for their cells.</summary>
    [Description(RulesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument<string>> Rules { get; set => field = value ?? new(); } = new();

    /// <summary>Accept columns without rules. Defaults to false.</summary>
    [Description(AllowExtraColumnsDescription)]
    public InArgument<bool> AllowExtraColumns { get; set; } = false;

    /// <inheritdoc cref="ValidateArguments.Culture"/>
    [Description(ValidateArguments.CultureDescription)]
    public InArgument<string> Culture { get; set; } = new();

    /// <summary>Raise one exception if the table is invalid. Defaults to true.</summary>
    [Description(ValidateArguments.ThrowOnInvalidDescription)]
    public InArgument<bool> ThrowOnInvalid { get; set; } = true;

    /// <summary>Add rejected values and the names of extra columns to the messages. Defaults to false because messages reach logs and queue items.</summary>
    [Description(IncludeRejectedValuesDescription)]
    public InArgument<bool> IncludeRejectedValues { get; set; } = false;

    /// <summary>Whether the columns and every row satisfy the rules.</summary>
    [Description(ValidateArguments.IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>The problems of the columns, then those of each row in order, or an empty array.</summary>
    [Description(ErrorsDescription)]
    public OutArgument<DataValidationError[]> Errors { get; set; } = new();

    /// <summary>Copies of the rows without problems. Together with <see cref="ErrorRows"/> it holds every row exactly once.</summary>
    [Description(ValidRowsDescription)]
    public OutArgument<DataTable> ValidRows { get; set; } = new();

    /// <summary>Copies of the other rows with an added column that explains their problems.</summary>
    [Description(ErrorRowsDescription)]
    public OutArgument<DataTable> ErrorRows { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        RuleGrid.Register(metadata, this, Rules, table: true);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var (fields, reader) = RuleGrid.Read(context, Name, Rules, Culture, table: true);
        var table = DataTable?.Get(context) ?? throw new ArgumentNullException(nameof(DataTable), "Validate Data Table needs a data table.");
        var check = new TableCheck(table, IncludeRejectedValues?.Get(context) == true);
        check.Run(fields, reader, AllowExtraColumns?.Get(context) == true);
        var errors = check.Errors;
        IsValid?.Set(context, errors.Length == 0);
        Errors?.Set(context, errors);
        ValidRows?.Set(context, check.Copy(withErrors: false));
        ErrorRows?.Set(context, check.Copy(withErrors: true));
        if (errors.Length > 0 && StepSettings.IsOn(context, ThrowOnInvalid)) throw ValidationReport.Failure(Name, errors);
    }
}
