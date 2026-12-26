using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Super.Cli.Access;

/// <summary>Reads the events of files, query results of Log Analytics and exports of Splunk.</summary>
internal sealed class EventReader(IReadOnlyDictionary<string, string> columns, int azureRows = EventReader.AzureRows)
{
    // Azure returns at most about 100 MiB for one query, so such an answer fits into memory.
    internal const int MaxDocument = 128 * 1024 * 1024;
    /// <summary>The most rows that Azure returns. A CSV file has no other sign that the rest is missing.</summary>
    internal const int AzureRows = 500_000;

    /// <summary>Lines or rows that hold no event of a supported version.</summary>
    internal long Unreadable { get; private set; }
    /// <summary>Files with an error that Azure or Splunk reported, with only a preview, with a second table or with as many rows as Azure returns, so results can be missing.</summary>
    internal int PartialFiles { get; private set; }

    // A replaced character would make another name out of a damaged one.
    private static readonly Encoding Strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private bool _partial, _preview;

    /// <summary>Files of a folder in a fixed order, or the file itself.</summary>
    internal static IEnumerable<string> Expand(string path)
    {
        if (!Directory.Exists(path)) return [path];
        var files = Directory.EnumerateFiles(path)
            .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".jsonl" or ".json" or ".csv").Order(StringComparer.Ordinal).ToArray();
        return files.Length != 0 ? files : throw new InvalidDataException("The folder has no .jsonl, .json or .csv file.");
    }

    internal async IAsyncEnumerable<(DateTime Time, EventRecord Record)> ReadAsync(string path, [EnumeratorCancellation] CancellationToken token)
    {
        await using var stream = new FileStream(path, new FileStreamOptions
        {
            // A job can still have its file open for writing.
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        });
        var head = new byte[4096];
        int count = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, token);
        int mark = head.AsSpan(0, count).StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        stream.Position = mark;
        _partial = _preview = false;
        var format = Detect(head.AsSpan(mark, count - mark));
        if (format == Format.Lines && await IsDocumentAsync(stream, token)) format = Format.Document;
        stream.Position = mark;
        long read = 0;
        var rows = format switch
        {
            Format.Lines => LinesAsync(stream, token),
            Format.Document => DocumentAsync(stream, token),
            _ => CsvAsync(stream, token)
        };
        await foreach (var record in rows.WithCancellation(token))
        {
            read++;
            if (record?.Validate() is { } time) yield return (time, record);
            else Unreadable++;
        }
        // The result after a preview is missing.
        if (_partial || _preview || format != Format.Lines && read == azureRows) PartialFiles++;
    }

    private enum Format { Lines, Document, Csv }

    private static Format Detect(ReadOnlySpan<byte> head)
    {
        var text = head.TrimStart(" \t\r\n"u8);
        return text.IsEmpty || text[0] == '{' ? Format.Lines : text[0] == '[' ? Format.Document : Format.Csv;
    }

    // Looks at the fields of the first object, in any order and as far as its end. One token at a time is in memory.
    private static async Task<bool> IsDocumentAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        int length = 0;
        JsonReaderState state = default;
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), token);
            length += read;
            if (IsDocument(buffer.AsSpan(0, length), read == 0, ref state, out int used) is { } found) return found;
            length -= used;
            buffer.AsSpan(used, length).CopyTo(buffer);
            if (length < buffer.Length) continue;
            // As one line, this is too long to be an event and counts as unreadable.
            if (length >= LineReader.MaxLine) return false;
            Array.Resize(ref buffer, length * 2);
        }
    }

    // Null if the object goes on after these bytes.
    private static bool? IsDocument(ReadOnlySpan<byte> bytes, bool last, ref JsonReaderState state, out int used)
    {
        used = 0;
        try
        {
            var reader = new Utf8JsonReader(bytes, last, state);
            while (reader.Read())
            {
                if (reader.CurrentDepth == 0 && reader.TokenType == JsonTokenType.EndObject) return false;
                // The results endpoint of Splunk returns one document. Its export endpoint returns lines.
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName && (reader.ValueTextEquals("tables") ||
                    reader.ValueTextEquals("error") || reader.ValueTextEquals("results") || reader.ValueTextEquals("init_offset"))) return true;
            }
            (used, state) = ((int)reader.BytesConsumed, reader.CurrentState);
            return last ? false : null;
        }
        // The first line is broken. The others can still be events.
        catch (JsonException) { return false; }
    }

    private async IAsyncEnumerable<EventRecord?> LinesAsync(Stream stream, [EnumeratorCancellation] CancellationToken token)
    {
        var lines = new LineReader(stream);
        while (await lines.ReadAsync(token))
        {
            if (lines.TooLong) yield return null;
            else if (!lines.Line.Span.Trim(" \t\r"u8).IsEmpty && ReadLine(lines.Line, out var record)) yield return record;
        }
    }

    // False for a line of Splunk that is no result.
    private bool ReadLine(ReadOnlyMemory<byte> line, out EventRecord? record)
    {
        record = null;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return true;
            // A problem also counts if only a preview names it.
            _partial |= HasProblem(root);
            // Splunk repeats the results of a running search. Only the final ones count.
            if (root.TryGetProperty("preview", out var preview)) _preview = preview.ValueKind == JsonValueKind.True;
            if (preview.ValueKind == JsonValueKind.True) return false;
            if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object) root = result;
            // Anything else in the line could be an event in a format that this reader does not know.
            else if (root.EnumerateObject().Any() && root.EnumerateObject().All(field => field.Name is "preview" or "offset" or "lastrow" or "messages"))
                return false;
            record = ReadRow(root.EnumerateObject().Select(field => (Field(field.Name), field.Value)));
        }
        // The second one is text that is not valid UTF-8.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return true;
    }

    private static bool HasProblem(JsonElement root) =>
        root.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array &&
        messages.EnumerateArray().Any(message => message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            type.GetString()!.ToUpperInvariant() is "WARN" or "ERROR" or "FATAL");

    private async IAsyncEnumerable<EventRecord?> DocumentAsync(FileStream stream, [EnumeratorCancellation] CancellationToken token)
    {
        if (stream.Length > MaxDocument)
            throw new InvalidDataException("A JSON document can have 128 MiB. Split the query, or export JSON Lines or CSV.");
        using var json = await ParseAsync(stream, token);
        bool splunk = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("results", out var results) &&
            results.ValueKind == JsonValueKind.Array;
        if (splunk) _partial |= Checked(() => HasProblem(json.RootElement));
        if (splunk && json.RootElement.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.True)
        {
            _preview = true;
            yield break;
        }
        if (splunk || json.RootElement.ValueKind == JsonValueKind.Array)
        {
            // az monitor log-analytics query returns one object for each row too.
            foreach (var row in (splunk ? json.RootElement.GetProperty("results") : json.RootElement).EnumerateArray())
                yield return row.ValueKind == JsonValueKind.Object ? Checked(() => ReadRow(row.EnumerateObject().Select(field => (Field(field.Name), field.Value)))) : null;
            yield break;
        }
        // The query API answers with tables, and with an error next to them if the result is not complete.
        _partial |= json.RootElement.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null;
        var table = Table(json.RootElement);
        // Only a query with several results has more tables. Nobody reads those.
        _partial |= json.RootElement.GetProperty("tables").GetArrayLength() > 1;
        var header = Checked(() => Header(table.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString() ?? "")));
        foreach (var row in table.GetProperty("rows").EnumerateArray())
            yield return row.ValueKind == JsonValueKind.Array && row.GetArrayLength() == header.Length
                ? Checked(() => ReadRow(row.EnumerateArray().Select((value, i) => (header[i], value)))) : null;
    }

    // The parser checks a text only when somebody asks for it.
    private static T Checked<T>(Func<T> read)
    {
        try { return read(); }
        catch (InvalidOperationException) { throw NotUtf8(); }
    }

    private static InvalidDataException NotUtf8() => new("The file is not valid UTF-8.");

    private static async Task<JsonDocument> ParseAsync(Stream stream, CancellationToken token)
    {
        try { return await JsonDocument.ParseAsync(stream, default, token); }
        // The message of the parser can repeat a part of the text.
        catch (JsonException) { throw new InvalidDataException("The JSON document is not complete or not valid."); }
    }

    private static JsonElement Table(JsonElement root)
    {
        if (root.TryGetProperty("tables", out var tables) && tables.ValueKind == JsonValueKind.Array && tables.GetArrayLength() > 0 &&
            tables[0].ValueKind == JsonValueKind.Object && tables[0].TryGetProperty("columns", out var columns) &&
            columns.ValueKind == JsonValueKind.Array && columns.EnumerateArray().All(column => column.ValueKind == JsonValueKind.Object &&
                column.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) &&
            tables[0].TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array) return tables[0];
        throw new InvalidDataException("The JSON document has no result table.");
    }

    private async IAsyncEnumerable<EventRecord?> CsvAsync(Stream stream, [EnumeratorCancellation] CancellationToken token)
    {
        using var text = new StreamReader(stream, Strict, leaveOpen: true);
        var csv = new CsvReader(text);
        var header = Header(await NextAsync() ?? []);
        while (await NextAsync() is { } values)
        {
            if (values is [""]) continue;
            if (values.Count != header.Length) yield return null;
            else yield return ReadRow(values.Select((value, i) => (header[i], value)));
        }

        async Task<List<string>?> NextAsync()
        {
            try { return await csv.ReadAsync(token); }
            catch (DecoderFallbackException) { throw NotUtf8(); }
        }
    }

    private string? Field(string column) => columns.GetValueOrDefault(column) ?? EventRecord.Resolve(column);

    private string?[] Header(IEnumerable<string> names)
    {
        var header = names.Select(name => Field(name.Trim())).ToArray();
        return header.Contains(EventRecord.Record) || header.Contains("security.event") && (header.Contains("security.time") || header.Contains("_time"))
            ? header
            : throw new InvalidDataException("No column holds the record or the fields security.time and security.event. Name the columns with --mapping.");
    }

    private static EventRecord? ReadRow(IEnumerable<(string? Field, JsonElement Value)> fields)
    {
        var record = new EventRecord();
        bool clear = true;
        foreach (var (field, value) in fields)
        {
            if (field == null) continue;
            // Splunk writes a list if it found a field twice. Different values leave open what the step did.
            var single = value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 ? value[0] : value;
            if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Skip(1).Any(other => !JsonElement.DeepEquals(single, other)))
            {
                clear = false;
                continue;
            }
            if (field == EventRecord.Record && single.ValueKind == JsonValueKind.Object) return EventRecord.Parse(single);
            if (single.ValueKind != JsonValueKind.String) continue;
            string text = single.GetString()!;
            if (field != EventRecord.Record) clear &= record.Set(field, text);
            else if (text.Length != 0) return EventRecord.Parse(text);
        }
        return clear ? record : null;
    }

    private static EventRecord? ReadRow(IEnumerable<(string? Field, string Value)> fields)
    {
        var record = new EventRecord();
        bool clear = true;
        foreach (var (field, value) in fields)
        {
            if (field == EventRecord.Record && value.Length != 0) return EventRecord.Parse(value);
            if (field is null or EventRecord.Record) continue;
            // Splunk writes a list as the lines of one cell.
            var lines = value.Contains('\n') ? value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [value];
            foreach (string line in lines) clear &= record.Set(field, line);
        }
        return clear ? record : null;
    }
}
