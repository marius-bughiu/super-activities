using System.Globalization;
using Super.Shared;

namespace Super.Data.Activities;

/// <summary>Converts files row by row. Neither direction loads the file.</summary>
internal static class CsvConversion
{
    internal static long ToParquet(string source, string target, CsvOptions options, IReadOnlyDictionary<string, string>? types,
        ParquetCompression compression, int groupRows, CancellationToken cancellation)
    {
        CheckDifferent(source, target);
        using var text = CsvReader.Open(source, options.Encoding);
        var csv = new CsvReader(text, options.Delimiter, cancellation);
        var record = new List<CsvField>();
        bool any = csv.Read(record);
        if (!any) throw new FormatException("The CSV file is empty.");
        string[] names = [.. record.Select((field, index) => options.HasHeader ? field.Text.Trim() : $"Column{index + 1}")];
        for (int i = 0; i < names.Length; i++)
            if (names[i].Length == 0) throw new FormatException($"Line 1: the CSV file has no name for column {i + 1}.");
        ColumnInference.CheckNames(types, names);
        // Without a type the text stays as it is. A guess could change values such as 007.
        DataField[] fields = [.. names.Select(name => new DataField(name, types is not null && types.TryGetValue(name, out var type) ? ColumnType.Parse(type, name) : new(ColumnKind.String), Nullable: true))];
        if (options.HasHeader) any = Next(csv, record, fields.Length);
        return ReplacedFile.Write(target, "super-data", file =>
        {
            var writer = new ParquetWriter(file, fields, compression, groupRows);
            var row = new object?[fields.Length];
            for (; any; any = Next(csv, record, fields.Length))
            {
                cancellation.ThrowIfCancellationRequested();
                if (record.Count != fields.Length) throw csv.Fail($"has {record.Count} fields instead of {fields.Length}");
                for (int i = 0; i < row.Length; i++)
                {
                    var (value, quoted) = record[i];
                    var type = fields[i].Type;
                    if (value.Length == 0 && (!quoted || type.Kind is not (ColumnKind.String or ColumnKind.Binary))) row[i] = null;
                    else if (type.Kind is ColumnKind.String or ColumnKind.Char) row[i] = value;
                    else
                    {
                        try { row[i] = TextValue.Parse(value, type, options.Culture); }
                        catch (FormatException error) { throw csv.Fail($"has a value in column '{fields[i].Name}' that {error.Message}"); }
                    }
                }
                try { writer.Add(row); }
                catch (ArgumentException error) { throw csv.Fail($"cannot be converted. {error.Message.TrimEnd('.')}"); }
            }
            writer.Finish();
            return writer.Rows;
        }, cancellation);
    }

    // Skips empty lines. In a file with one column they are missing values.
    private static bool Next(CsvReader csv, List<CsvField> record, int fields)
    {
        while (csv.Read(record))
            if (fields == 1 || record is not [{ Text.Length: 0, Quoted: false }]) return true;
        return false;
    }

    internal static long FromParquet(string source, string target, CsvOptions options, IEnumerable<string>? columns, CancellationToken cancellation)
    {
        CheckDifferent(source, target);
        // Exact text for every column, so that no value depends on what .NET can hold.
        using var text = new ParquetSource(source, columns, allText: true, cancellation: cancellation);
        return ReplacedFile.Write(target, "super-data", file =>
        {
            using var output = new StreamWriter(file, Cell.Utf8, 64 * 1024, leaveOpen: true) { AutoFlush = false };
            var writer = new CsvWriter(output, options.Delimiter);
            if (options.HasHeader) writer.Write(text.Fields.Select(field => field.Name).ToArray());
            var row = new object?[text.Fields.Length];
            var record = new string?[row.Length];
            long count = 0;
            for (; text.Read(row, cancellation) >= 0; count++)
            {
                for (int i = 0; i < row.Length; i++) record[i] = (string?)row[i];
                writer.Write(record);
            }
            return count;
        }, cancellation);
    }

    private static void CheckDifferent(string source, string target)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The source and the target must be different files.");
    }
}

internal sealed record CsvOptions(char Delimiter, bool HasHeader, string? Encoding = null, CultureInfo? Culture = null);
