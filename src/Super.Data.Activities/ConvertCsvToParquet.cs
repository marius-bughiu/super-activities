using System.Activities;
using System.ComponentModel;

namespace Super.Data.Activities;

/// <summary>Converts a CSV file to a Parquet file row by row, without loading it.</summary>
[DisplayName("Convert CSV to Parquet")]
[Description("Converts a CSV file to a Parquet file row by row, without loading it.")]
public sealed class ConvertCsvToParquet : DataActivity
{
    internal const string SourceFileDescription = "CSV file to read.";
    internal const string TargetFileDescription = "Parquet file to write. The folder must exist. An existing file is replaced after the last row was written.";
    internal const string ColumnTypesDescription = "Types by column name, such as decimal(18,2), int64 or date. A column without a type stays text, so that a value such as 007 does not change.";
    internal const string HasHeaderDescription = "The first line has the names of the columns. Off names them Column1, Column2 and so on.";
    internal const string CultureDescription = "Culture of numbers and dates, such as de-DE. A date needs a year of four digits. Empty expects a decimal point, no thousands separator and ISO 8601 dates.";
    internal const string EncodingDescription = "Encoding of the CSV file, such as windows-1252. Empty uses the byte order mark or UTF-8.";
    internal const string CompressionDescription = "Compression of the Parquet file. Snappy is the default and works with every reader.";
    internal const string RowGroupSizeDescription = "Largest number of rows in one row group. Defaults to 100000. A row group also ends after 256 MiB.";
    internal const string RowCountDescription = "Number of rows written.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ConvertCsvToParquet() => DisplayName = "Convert CSV to Parquet";

    /// <summary>CSV file to read.</summary>
    [RequiredArgument, Description(SourceFileDescription)]
    public InArgument<string> SourceFile { get; set; } = new();

    /// <summary>Parquet file to write. The folder must exist. An existing file is replaced after the last row was written.</summary>
    [RequiredArgument, Description(TargetFileDescription)]
    public InArgument<string> TargetFile { get; set; } = new();

    /// <summary>Types by column name, such as decimal(18,2), int64 or date. A column without a type stays text, so that a value such as 007 does not change.</summary>
    [Description(ColumnTypesDescription)]
    public InArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <summary>Character between the fields. Defaults to a comma.</summary>
    [Description(Input.DelimiterDescription)]
    public InArgument<string> Delimiter { get; set; } = ",";

    /// <summary>The first line has the names of the columns. Off names them Column1, Column2 and so on.</summary>
    [Description(HasHeaderDescription)]
    public InArgument<bool> HasHeader { get; set; } = true;

    /// <summary>Culture of numbers and dates, such as de-DE. Empty expects a decimal point, no thousands separator and ISO 8601 dates.</summary>
    [Description(CultureDescription)]
    public InArgument<string> Culture { get; set; } = new();

    /// <summary>Encoding of the CSV file, such as windows-1252. Empty uses the byte order mark or UTF-8.</summary>
    [Description(EncodingDescription)]
    public InArgument<string> Encoding { get; set; } = new();

    /// <summary>Compression of the Parquet file. Snappy is the default and works with every reader.</summary>
    [Description(CompressionDescription)]
    public ParquetCompression Compression { get; set; }

    /// <summary>Largest number of rows in one row group. Defaults to 100000.</summary>
    [Description(RowGroupSizeDescription)]
    public InArgument<int> RowGroupSize { get; set; } = 100_000;

    /// <summary>Number of rows written.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var (source, target) = (Input.Path(SourceFile, context, nameof(SourceFile)), Input.Path(TargetFile, context, nameof(TargetFile)));
        var types = ColumnTypes.Get(context) is { } given ? new Dictionary<string, string>(given) : null;
        var options = new CsvOptions(Input.Delimiter(Delimiter, context, nameof(Delimiter)), HasHeader.Get(context), Encoding.Get(context), Input.Culture(Culture.Get(context)));
        var compression = Input.Defined(Compression, nameof(Compression));
        int size = Input.Positive(RowGroupSize, context, nameof(RowGroupSize), 10_000_000);
        return cancellation =>
        {
            long rows = CsvConversion.ToParquet(source, target, options, types, compression, size, cancellation);
            return done => RowCount.Set(done, rows);
        };
    }
}
