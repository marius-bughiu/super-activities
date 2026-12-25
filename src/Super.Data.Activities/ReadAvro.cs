using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>Reads an Avro object container file into a DataTable.</summary>
[DisplayName("Read Avro")]
[Description("Reads an Avro object container file into a DataTable.")]
public sealed class ReadAvro : DataActivity
{
    internal const string FilePathDescription = "Avro container file to read. It carries its own schema.";
    internal const string TableDescription = "DataTable with one typed column for each field of the file.";
    internal const string SchemaDescription = "Avro schema of the file as JSON text.";

    /// <summary>Creates the activity with its registered name.</summary>
    public ReadAvro() => DisplayName = "Read Avro";

    /// <summary>Avro container file to read. It carries its own schema.</summary>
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

    /// <summary>DataTable with one typed column for each field of the file.</summary>
    [Description(TableDescription)]
    public OutArgument<DataTable> Table { get; set; } = new();

    /// <summary>Avro schema of the file as JSON text.</summary>
    [Description(SchemaDescription)]
    public OutArgument<string> Schema { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var (columns, text) = (Input.Names(Columns, context), Input.Names(TextColumns, context));
        int limit = Input.Positive(MaxRows, context, nameof(MaxRows));
        return cancellation =>
        {
            using var source = new AvroSource(path, columns, text, cancellation);
            var table = source.ReadAll(limit, cancellation);
            return done =>
            {
                Table.Set(done, table);
                Schema.Set(done, source.SchemaText);
            };
        };
    }
}
