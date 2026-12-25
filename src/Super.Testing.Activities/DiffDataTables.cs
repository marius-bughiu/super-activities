using System.Activities;
using System.ComponentModel;
using System.Data;
using Super.Extensions;

namespace Super.Testing.Activities;

/// <summary>Compares two DataTables and names each different cell by the key of its row and its column.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Compares two DataTables by key columns and lists each different cell, row and column. Writes nothing to the log.")]
public sealed class DiffDataTables : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Diff Data Tables";
    internal const string ExpectedDescription = "Table with the correct values.";
    internal const string ActualDescription = "Table to check.";
    internal const string KeyColumnsDescription = "Names of the columns that identify a row, such as {\"OrderId\"}. Leave it empty to compare the rows by position.";
    internal const string IgnoredColumnsDescription = "Names of columns to leave out, such as {\"UpdatedAt\"}.";
    internal const string CheckRowOrderDescription = "Report rows that moved. Needs key columns. Off by default.";
    internal const string NumericToleranceDescription = "Largest allowed difference between two numbers, such as 0.01. Zero by default. Key columns ignore it.";
    internal const string DateToleranceDescription = "Largest allowed difference between two dates, such as 00:00:01. Zero by default. Key columns ignore it.";
    internal const string IgnoreCaseDescription = "Treat upper and lower case text as equal. Off by default.";
    internal const string TrimTextDescription = "Ignore white space at the start and the end of text. Off by default.";
    internal const string EmptyEqualsNullDescription = "Treat empty text and a missing value (DBNull) as equal. Off by default.";
    internal const string ConvertTextDescription = "Compare text with a number or a date by value, such as \"10.50\" with 10.5. Reads a decimal point and ISO 8601 dates. Off by default.";
    internal const string MaxDifferencesDescription = "Number of differences to return. Difference count includes the others. 10000 by default.";
    internal const string AreEqualDescription = "True if there is no difference.";
    internal const string DifferencesDescription = "One row per difference with Kind, RowKey, Column, Expected, Actual, ExpectedRow and ActualRow. The values can be personal data.";
    internal const string DifferenceCountDescription = "Number of all differences.";
    internal const string DuplicateKeysDescription = "Number of keys that more than one row of a table has. Their rows are compared in the order of the table.";

    /// <summary>Creates the activity with its registered name.</summary>
    public DiffDataTables() => DisplayName = DefaultDisplayName;

    /// <summary>The table with the correct values.</summary>
    [RequiredArgument, Description(ExpectedDescription)]
    public InArgument<DataTable> Expected { get; set; } = new();

    /// <summary>The table to check.</summary>
    [RequiredArgument, Description(ActualDescription)]
    public InArgument<DataTable> Actual { get; set; } = new();

    /// <summary>Columns that identify a row. Empty compares by position.</summary>
    [Description(KeyColumnsDescription)]
    public InArgument<IEnumerable<string>> KeyColumns { get; set; } = new();

    /// <summary>Columns to leave out.</summary>
    [Description(IgnoredColumnsDescription)]
    public InArgument<IEnumerable<string>> IgnoredColumns { get; set; } = new();

    /// <summary>Report rows that moved. Defaults to false.</summary>
    [Description(CheckRowOrderDescription)]
    public InArgument<bool> CheckRowOrder { get; set; } = false;

    /// <summary>Largest allowed difference between two numbers. Defaults to zero.</summary>
    [Description(NumericToleranceDescription)]
    public InArgument<double> NumericTolerance { get; set; } = new();

    /// <summary>Largest allowed difference between two dates. Defaults to zero.</summary>
    [Description(DateToleranceDescription)]
    public InArgument<TimeSpan> DateTolerance { get; set; } = TimeSpan.Zero;

    /// <summary>Compare text without its case. Defaults to false.</summary>
    [Description(IgnoreCaseDescription)]
    public InArgument<bool> IgnoreCase { get; set; } = false;

    /// <summary>Compare text without white space around it. Defaults to false.</summary>
    [Description(TrimTextDescription)]
    public InArgument<bool> TrimText { get; set; } = false;

    /// <summary>Treat empty text and DBNull as equal. Defaults to false.</summary>
    [Description(EmptyEqualsNullDescription)]
    public InArgument<bool> EmptyEqualsNull { get; set; } = false;

    /// <summary>Read text as a number or a date if the other value is one. Defaults to false.</summary>
    [Description(ConvertTextDescription)]
    public InArgument<bool> ConvertText { get; set; } = false;

    /// <summary>Number of differences to return. Defaults to 10000.</summary>
    [Description(MaxDifferencesDescription)]
    public InArgument<int> MaxDifferences { get; set; } = 10_000;

    /// <summary>Whether the tables are equal.</summary>
    [Description(AreEqualDescription)]
    public OutArgument<bool> AreEqual { get; set; } = new();

    /// <summary>One row per difference.</summary>
    [Description(DifferencesDescription)]
    public OutArgument<DataTable> Differences { get; set; } = new();

    /// <summary>Number of all differences, including those left out of the table.</summary>
    [Description(DifferenceCountDescription)]
    public OutArgument<long> DifferenceCount { get; set; } = new();

    /// <summary>Number of keys that are not unique.</summary>
    [Description(DuplicateKeysDescription)]
    public OutArgument<int> DuplicateKeys { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        double tolerance = NumericTolerance.Get(context);
        var dates = DateTolerance.Get(context);
        int limit = MaxDifferences.Get(context);
        if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(NumericTolerance), "Use zero or a positive number.");
        if (dates < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(DateTolerance), "Use zero or a positive duration.");
        if (limit < 1) throw new ArgumentOutOfRangeException(nameof(MaxDifferences), "Use 1 or more.");
        var diff = TableDiff.Compare(
            Expected.Get(context) ?? throw new ArgumentNullException(nameof(Expected)),
            Actual.Get(context) ?? throw new ArgumentNullException(nameof(Actual)),
            new()
            {
                KeyColumns = KeyColumns.Get(context) ?? [],
                IgnoredColumns = IgnoredColumns.Get(context) ?? [],
                CheckRowOrder = CheckRowOrder.Get(context),
                MaxDifferences = limit,
                Rules = new()
                {
                    NumericTolerance = tolerance,
                    DateTolerance = dates,
                    IgnoreCase = IgnoreCase.Get(context),
                    TrimText = TrimText.Get(context),
                    EmptyEqualsNull = EmptyEqualsNull.Get(context),
                    ConvertText = ConvertText.Get(context)
                }
            });
        AreEqual.Set(context, diff.Count == 0);
        Differences.Set(context, diff.Differences);
        DifferenceCount.Set(context, diff.Count);
        DuplicateKeys.Set(context, diff.DuplicateKeys);
    }
}
