using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>Reads the columns, types and number of rows of a Parquet file without its data.</summary>
[DisplayName("Get Parquet Schema")]
[Description("Reads the columns, types and number of rows of a Parquet file without its data.")]
public sealed class GetParquetSchema : DataActivity
{
    internal const string FilePathDescription = "Parquet file to describe.";
    internal const string ColumnsDescription = "DataTable with the columns Name, Type, Nullable, NetType and ParquetType. ColumnTypes accepts the values of Type.";
    internal const string RowCountDescription = "Number of rows in the file.";
    internal const string RowGroupCountDescription = "Number of row groups in the file.";

    /// <summary>Creates the activity with its registered name.</summary>
    public GetParquetSchema() => DisplayName = "Get Parquet Schema";

    /// <summary>Parquet file to describe.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>DataTable with the columns Name, Type, Nullable, NetType and ParquetType. ColumnTypes accepts the values of Type.</summary>
    [Description(ColumnsDescription)]
    public OutArgument<DataTable> Columns { get; set; } = new();

    /// <summary>Number of rows in the file.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    /// <summary>Number of row groups in the file.</summary>
    [Description(RowGroupCountDescription)]
    public OutArgument<int> RowGroupCount { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        return cancellation =>
        {
            using var source = new ParquetSource(path, cancellation: cancellation);
            var columns = ParquetDescription.Create(source);
            var (rows, groups) = (source.Metadata.Rows, source.Metadata.Groups.Count);
            return done =>
            {
                Columns.Set(done, columns);
                RowCount.Set(done, rows);
                RowGroupCount.Set(done, groups);
            };
        };
    }
}
