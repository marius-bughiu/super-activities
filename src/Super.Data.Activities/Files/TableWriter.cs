using System.Data;
using Super.Shared;

namespace Super.Data.Activities;

/// <summary>Writes tables to files. The target changes only after the last byte.</summary>
internal static class TableWriter
{
    private const string Prefix = "super-data";

    internal static long ToParquet(string path, DataTable table, IReadOnlyDictionary<string, string>? types, ParquetCompression compression, int groupRows, CancellationToken cancellation)
    {
        var fields = ColumnInference.Read(table, types, cancellation);
        return ReplacedFile.Write(path, Prefix, file =>
        {
            var writer = new ParquetWriter(file, fields, compression, groupRows);
            foreach (var row in ColumnInference.Rows(table))
            {
                cancellation.ThrowIfCancellationRequested();
                writer.Add(row.ItemArray);
            }
            writer.Finish();
            return writer.Rows;
        }, cancellation);
    }

    internal static long ToAvro(string path, DataTable table, string? schema, IReadOnlyDictionary<string, string>? types, AvroCompression compression, CancellationToken cancellation)
    {
        var fields = schema is null ? ColumnInference.Read(table, types, cancellation) : ColumnInference.ForSchema(table);
        schema ??= AvroWriter.CreateSchema(fields);
        return ReplacedFile.Write(path, Prefix, file =>
        {
            var writer = new AvroWriter(file, fields, schema, compression);
            foreach (var row in ColumnInference.Rows(table))
            {
                cancellation.ThrowIfCancellationRequested();
                writer.Add(row.ItemArray);
            }
            writer.Finish();
            return writer.Rows;
        }, cancellation);
    }

    internal static void WriteText(string path, string text, CancellationToken cancellation) => ReplacedFile.Write(path, Prefix, file =>
    {
        file.Write(Cell.Utf8.GetBytes(text));
        return true;
    }, cancellation);
}
