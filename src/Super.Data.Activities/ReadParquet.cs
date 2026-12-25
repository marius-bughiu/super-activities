using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>Reads a Parquet file into a DataTable.</summary>
[DisplayName("Read Parquet")]
[Description("Reads a Parquet file into a DataTable.")]
public sealed class ReadParquet : DataActivity
{
    internal const string FilePathDescription = "Parquet file to read.";
    internal const string TableDescription = "DataTable with one typed column for each column of the file.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ReadParquet() => DisplayName = "Read Parquet";

    /// <summary>Parquet file to read.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Names of the columns to read. Empty reads all columns.</summary>
    [Description(Input.ColumnsDescription)]
    public InArgument<IEnumerable<string>> Columns { get; set; } = new();

    /// <summary>Names of columns to return as exact text.</summary>
    [Description(Input.TextColumnsDescription)]
    public InArgument<IEnumerable<string>> TextColumns { get; set; } = new();

    /// <summary>Largest number of rows to load. A larger file fails. Defaults to 1000000.</summary>
    [Description(Input.MaxRowsDescription)]
    public InArgument<int> MaxRows { get; set; } = 1_000_000;

    /// <summary>DataTable with one typed column for each column of the file.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable> Table { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var (columns, text) = (Input.Names(Columns, context), Input.Names(TextColumns, context));
        int limit = Input.Positive(MaxRows, context, nameof(MaxRows));
        return cancellation =>
        {
            using var source = new ParquetSource(path, columns, text, cancellation: cancellation);
            var table = source.ReadAll(limit, cancellation);
            return done => Table.Set(done, table);
        };
    }
}
