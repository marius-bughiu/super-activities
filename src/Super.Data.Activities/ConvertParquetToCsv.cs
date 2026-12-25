using System.Activities;
using System.ComponentModel;

namespace Super.Data.Activities;

/// <summary>Converts a Parquet file to a CSV file row by row, without loading it.</summary>
[DisplayName("Convert Parquet to CSV")]
[Description("Converts a Parquet file to a CSV file row by row, without loading it.")]
public sealed class ConvertParquetToCsv : DataActivity
{
    internal const string SourceFileDescription = "Parquet file to read.";
    internal const string TargetFileDescription = "CSV file to write in UTF-8. The folder must exist. An existing file is replaced after the last row was written.";
    internal const string HasHeaderDescription = "Write the names of the columns as the first line.";
    internal const string RowCountDescription = "Number of rows written.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ConvertParquetToCsv() => DisplayName = "Convert Parquet to CSV";

    /// <summary>Parquet file to read.</summary>
    [RequiredArgument, Description(SourceFileDescription)]
    public InArgument<string> SourceFile { get; set; } = new();

    /// <summary>CSV file to write in UTF-8. The folder must exist. An existing file is replaced after the last row was written.</summary>
    [RequiredArgument, Description(TargetFileDescription)]
    public InArgument<string> TargetFile { get; set; } = new();

    /// <summary>Names of the columns to read. Empty reads all columns.</summary>
    [Description(Input.ColumnsDescription)]
    public InArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <summary>Character between the fields. Defaults to a comma.</summary>
    [Description(Input.DelimiterDescription)]
    public InArgument<string> Delimiter { get; set; } = ",";

    /// <summary>Write the names of the columns as the first line.</summary>
    [Description(HasHeaderDescription)]
    public InArgument<bool> HasHeader { get; set; } = true;

    /// <summary>Number of rows written.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var (source, target) = (Input.Path(SourceFile, context, nameof(SourceFile)), Input.Path(TargetFile, context, nameof(TargetFile)));
        var columns = Input.Names(Columns, context);
        var options = new CsvOptions(Input.Delimiter(Delimiter, context, nameof(Delimiter)), HasHeader.Get(context));
        return cancellation =>
        {
            long rows = CsvConversion.FromParquet(source, target, options, columns, cancellation);
            return done => RowCount.Set(done, rows);
        };
    }
}
