using System.Data;
using System.Globalization;

namespace Super.Data.Activities;

/// <summary>Reads the rows of a file in order.</summary>
internal abstract class RowSource : IDisposable
{
    private long _row;

    /// <summary>Columns in the order of the file, or as the caller listed them.</summary>
    internal DataField[] Fields { get; private protected init; } = [];

    private protected SourceFile File { get; init; } = null!;

    /// <summary>Fills the values of the next row and returns the bytes of its text and binary values, or -1 after the last row.</summary>
    private protected abstract long ReadRow(object?[] row);

    /// <summary>Reads the next row. An error names the row but no value.</summary>
    internal long Read(object?[] row, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        File.Cancellation = cancellation;
        try
        {
            long size = ReadRow(row);
            if (size >= 0) _row++;
            return size;
        }
        catch (Exception error) when (FileProblem.Describes(error)) { throw FileProblem.InRow(error, _row + 1); }
    }

    /// <summary>
    /// Reads up to the given number of rows into a new table, or returns null at the end of the file.
    /// A batch also ends when its text and binary values reach the byte limit, or at the limit for all values.
    /// </summary>
    internal DataTable? ReadBatch(int rows, long bytes, CancellationToken cancellation, int values = Limits.TableValues) =>
        ReadBatch(rows, bytes, cancellation, values, out _);

    private DataTable? ReadBatch(int rows, long bytes, CancellationToken cancellation, int values, out long size)
    {
        rows = Math.Min(rows, MostRows(values));
        File.Reopen();
        var table = NewTable();
        table.BeginLoadData();
        var row = new object?[Fields.Length];
        size = 0;
        while (table.Rows.Count < rows && size < bytes)
        {
            long read = Read(row, cancellation);
            if (read < 0) break;
            size += read;
            table.Rows.Add(row);
        }
        table.EndLoadData();
        table.AcceptChanges();
        return table.Rows.Count == 0 ? null : table;
    }

    /// <summary>Reads all rows. A file with more rows than the limit fails instead of returning a part.</summary>
    internal DataTable ReadAll(int limit, CancellationToken cancellation, int values = Limits.TableValues, long bytes = Limits.TableBytes)
    {
        var table = ReadBatch(limit, bytes, cancellation, values, out long size) ?? NewTable();
        int count = table.Rows.Count;
        // The last row of a batch can go beyond the limit. A whole table cannot.
        if (size > bytes) count--;
        else if (Read(new object?[Fields.Length], cancellation) < 0) return table;
        string reason = count == limit ? "the limit of MaxRows"
            : count == MostRows(values) ? $"and a table can have {values} values. Read fewer columns"
            : "and they have 1 GiB of text and binary data, the limit of a table. Read fewer columns";
        throw new InvalidOperationException($"The file has more than {count} rows, {reason}. Use For Each Data Batch for large files.");
    }

    private int MostRows(int values) => values / Math.Max(1, Fields.Length);

    /// <summary>Text and binary data. Other values have a small fixed size.</summary>
    private protected static long Bytes(object? value) => value switch { string text => 2L * text.Length, byte[] bytes => bytes.Length, _ => 0 };

    private DataTable NewTable()
    {
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        foreach (var field in Fields)
        {
            if (table.Columns.Contains(field.Name) && table.Columns[field.Name]!.ColumnName == field.Name)
                throw new InvalidDataException($"The file has two columns with the name '{field.Name}'. Read one of them with another tool.");
            var column = new DataColumn(field.Name, field.Type.ClrType) { AllowDBNull = field.Nullable };
            // Other columns drop the kind of a DateTime.
            if (field.Type.Kind == ColumnKind.UtcDateTime) column.DateTimeMode = DataSetDateTime.Utc;
            table.Columns.Add(column);
        }
        return table;
    }

    /// <summary>Picks the requested columns in their order. An empty list means all.</summary>
    private protected static int[] Select(string[] names, IEnumerable<string>? wanted)
    {
        var list = wanted?.ToArray() ?? [];
        if (list.Length == 0) return [.. Enumerable.Range(0, names.Length)];
        // Both would read from the same place in the file.
        if (list.Distinct(StringComparer.Ordinal).Count() != list.Length) throw new ArgumentException("Columns names a column twice.");
        return [.. list.Select(name => Array.IndexOf(names, name) is >= 0 and var index ? index
            : throw new ArgumentException($"The file has no column '{name}'. Names are case-sensitive."))];
    }

    /// <summary>Opens a Parquet or Avro file by its first bytes.</summary>
    internal static RowSource Open(string path, IEnumerable<string>? columns, IEnumerable<string>? textColumns, CancellationToken cancellation = default)
    {
        var start = new byte[4];
        using (var file = System.IO.File.OpenRead(path)) _ = file.Read(start);
        if (start.AsSpan().SequenceEqual("Obj\u0001"u8)) return new AvroSource(path, columns, textColumns, cancellation);
        return new ParquetSource(path, columns, textColumns, cancellation: cancellation);
    }

    /// <summary>Releases the file. The next batch opens it again.</summary>
    internal void Close() => File.Dispose();

    public void Dispose() => File?.Dispose();
}

/// <summary>Turns the many errors of damaged data into one kind that names the place but never a value.</summary>
internal static class FileProblem
{
    internal static bool Describes(Exception error) => error is FormatException or InvalidDataException or IndexOutOfRangeException or
        ArgumentException or OverflowException or NotSupportedException or ZstdSharp.ZstdException or EndOfStreamException or System.Text.Json.JsonException;

    internal static Exception InRow(Exception error, long row) => new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Row {row}: the file {Text(error)}."), error is FormatException ? null : error);

    internal static Exception InFile(Exception error) => new InvalidDataException($"The file {Text(error)}.");

    /// <summary>Names the column of a conversion problem.</summary>
    internal static FormatException InColumn(Exception error, string column) =>
        new($"has a value in column '{column}' that {(error is OverflowException ? "is outside the range of its type" : error.Message)}");

    // Own messages continue the sentence. Others can describe internal details or quote data.
    private static string Text(Exception error) => error is FormatException or InvalidDataException or EndOfStreamException or NotSupportedException && Own(error.Message) ? error.Message.TrimEnd('.') : "has damaged data";

    private static bool Own(string message) => message.StartsWith("has ", StringComparison.Ordinal) || message.StartsWith("is ", StringComparison.Ordinal) ||
        message.StartsWith("ends ", StringComparison.Ordinal) || message.StartsWith("points ", StringComparison.Ordinal) || message.StartsWith("uses ", StringComparison.Ordinal) || message.StartsWith("keeps ", StringComparison.Ordinal);
}
