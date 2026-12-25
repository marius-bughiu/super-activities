using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>Writes a DataTable to a Parquet file. If a value does not fit, the previous file stays.</summary>
[DisplayName("Write Parquet")]
[Description("Writes a DataTable to a Parquet file. If a value does not fit, the previous file stays.")]
public sealed class WriteParquet : DataActivity
{
    internal const string FilePathDescription = "File to write. The folder must exist. An existing file is replaced after the last row was written.";
    internal const string TableDescription = "Table to write. Do not change it while the activity runs.";
    internal const string CompressionDescription = "Compression of the file. Snappy is the default and works with every reader.";
    internal const string RowGroupSizeDescription = "Largest number of rows in one row group. Defaults to 100000. Readers skip or load row groups as a whole.";
    internal const string RowCountDescription = "Number of rows written.";

    /// <summary>Creates the activity with its registered name.</summary>
    public WriteParquet() => DisplayName = "Write Parquet";

    /// <summary>File to write. The folder must exist. An existing file is replaced after the last row was written.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Table to write. Do not change it while the activity runs.</summary>
    [RequiredArgument, Description(TableDescription)]
    public InArgument<DataTable> Table { get; set; } = new();

    /// <summary>Types for some columns by column name, such as decimal(18,2).</summary>
    [Description(Input.ColumnTypesDescription)]
    public InArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <summary>Compression of the file. Snappy is the default and works with every reader.</summary>
    [Description(CompressionDescription)]
    public ParquetCompression Compression { get; set; }

    /// <summary>Largest number of rows in one row group. Defaults to 100000. Readers skip or load row groups as a whole.</summary>
    [Description(RowGroupSizeDescription)]
    public InArgument<int> RowGroupSize { get; set; } = 100_000;

    /// <summary>Number of rows written.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var table = Table.Get(context) ?? throw new ArgumentNullException(nameof(Table));
        var types = ColumnTypes.Get(context) is { } given ? new Dictionary<string, string>(given) : null;
        var compression = Input.Defined(Compression, nameof(Compression));
        int size = Input.Positive(RowGroupSize, context, nameof(RowGroupSize), 10_000_000);
        return cancellation =>
        {
            long rows = TableWriter.ToParquet(path, table, types, compression, size, cancellation);
            return done => RowCount.Set(done, rows);
        };
    }
}
