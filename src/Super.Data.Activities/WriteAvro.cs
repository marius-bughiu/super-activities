using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Data.Activities;

/// <summary>Writes a DataTable to an Avro object container file. If a value does not fit, the previous file stays.</summary>
[DisplayName("Write Avro")]
[Description("Writes a DataTable to an Avro object container file. If a value does not fit, the previous file stays.")]
public sealed class WriteAvro : DataActivity
{
    internal const string FilePathDescription = "File to write. The folder must exist. An existing file is replaced after the last row was written.";
    internal const string TableDescription = "Table to write. Do not change it while the activity runs.";
    internal const string SchemaDescription = "Avro schema as JSON text. It must be a record with a field for each column. Leave Schema and SchemaFile empty to create one from the table.";
    internal const string SchemaFileDescription = "File with the Avro schema, for example an avsc file. Set either Schema or SchemaFile.";
    internal const string ColumnTypesDescription = "Types for some columns, such as decimal(18,2) or timestamp(us), by column name. Only used without a schema.";
    internal const string CompressionDescription = "Compression of the file. Deflate is the default and works with every reader.";
    internal const string RowCountDescription = "Number of rows written.";

    /// <summary>Creates the activity with its registered name.</summary>
    public WriteAvro() => DisplayName = "Write Avro";

    /// <summary>File to write. The folder must exist. An existing file is replaced after the last row was written.</summary>
    [RequiredArgument, Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>Table to write. Do not change it while the activity runs.</summary>
    [RequiredArgument, Description(TableDescription)]
    public InArgument<DataTable> Table { get; set; } = new();

    /// <summary>Avro schema as JSON text. It must be a record with a field for each column. Leave Schema and SchemaFile empty to create one from the table.</summary>
    [Description(SchemaDescription)]
    public InArgument<string> Schema { get; set; } = new();

    /// <summary>File with the Avro schema, for example an avsc file. Set either Schema or SchemaFile.</summary>
    [Description(SchemaFileDescription)]
    public InArgument<string> SchemaFile { get; set; } = new();

    /// <summary>Types for some columns, such as decimal(18,2) or timestamp(us), by column name. Only used without a schema.</summary>
    [Description(ColumnTypesDescription)]
    public InArgument<Dictionary<string, string>> ColumnTypes { get; set; } = new();

    /// <summary>Compression of the file. Deflate is the default and works with every reader.</summary>
    [Description(CompressionDescription)]
    public AvroCompression Compression { get; set; }

    /// <summary>Number of rows written.</summary>
    [Description(RowCountDescription)]
    public OutArgument<long> RowCount { get; set; } = new();

    private protected override Func<CancellationToken, Action<AsyncCodeActivityContext>> Prepare(AsyncCodeActivityContext context)
    {
        var path = Input.Path(FilePath, context, nameof(FilePath));
        var table = Table.Get(context) ?? throw new ArgumentNullException(nameof(Table));
        var types = ColumnTypes.Get(context) is { } given ? new Dictionary<string, string>(given) : null;
        var (schema, schemaFile) = (Schema.Get(context), SchemaFile.Get(context));
        bool hasText = !string.IsNullOrWhiteSpace(schema), hasFile = !string.IsNullOrWhiteSpace(schemaFile);
        if (hasText && hasFile) throw new ArgumentException("Set either Schema or SchemaFile, not both.");
        if ((hasText || hasFile) && types is { Count: > 0 }) throw new ArgumentException("ColumnTypes has no effect with a schema. Change the types in the schema.");
        var compression = Input.Defined(Compression, nameof(Compression));
        return cancellation =>
        {
            long rows = TableWriter.ToAvro(path, table, hasFile ? StrictText.ReadFile(schemaFile!, "Avro schema", Limits.Metadata) : hasText ? schema : null, types, compression, cancellation);
            return done => RowCount.Set(done, rows);
        };
    }
}
