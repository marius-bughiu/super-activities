using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Super.Edi.Activities;

/// <summary>The JSON text of a document. A segment is an array with its identifier and its elements.</summary>
internal static class DocumentJson
{
    private const string Repeats = "repeats";

    internal static string Write(EdiDocument document, CancellationToken cancellation = default)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true }))
        {
            json.WriteStartObject();
            json.WriteString("format", document.Format == EdiFormat.X12 ? "X12" : "EDIFACT");
            json.WriteStartArray("interchanges");
            foreach (var interchange in document.Interchanges)
            {
                json.WriteStartObject();
                Write(json, interchange.Delimiters, document.Format);
                Line(json, "header", interchange.Header);
                if (interchange.Segments.Count > 0) Lines(json, "segments", interchange.Segments);
                json.WriteStartArray("groups");
                foreach (var group in interchange.Groups)
                {
                    json.WriteStartObject();
                    if (group.Header is not null) Line(json, "header", group.Header);
                    json.WriteStartArray("transactions");
                    foreach (var transaction in group.Transactions)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        json.WriteStartObject();
                        Line(json, "header", transaction.Header);
                        if (transaction.Mapped is var (map, item))
                        {
                            json.WritePropertyName("data");
                            Write(json, map.Root, item);
                        }
                        else Lines(json, "segments", transaction.Segments);
                        if (transaction.Trailer is { } end) Line(json, "trailer", end);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    if (group.Trailer is not null) Line(json, "trailer", group.Trailer);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                if (interchange.Trailer is not null) Line(json, "trailer", interchange.Trailer);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static void Write(Utf8JsonWriter json, Delimiters delimiters, EdiFormat format)
    {
        json.WriteStartObject("delimiters");
        json.WriteString("element", delimiters.Element.ToString());
        json.WriteString("component", delimiters.Component.ToString());
        json.WriteString("segment", delimiters.Segment.ToString());
        if (delimiters.Repetition is { } repetition) json.WriteString("repetition", repetition.ToString());
        if (format == EdiFormat.Edifact)
        {
            json.WriteString("release", delimiters.Release?.ToString());
            json.WriteString("decimal", delimiters.Decimal.ToString());
            json.WriteBoolean("una", delimiters.HasUna);
            json.WriteString("unaLineBreak", delimiters.UnaLineBreak);
        }
        json.WriteString("lineBreak", delimiters.LineBreak);
        json.WriteBoolean("endsWithLineBreak", delimiters.EndsWithLineBreak);
        json.WriteEndObject();
    }

    private static void Lines(Utf8JsonWriter json, string name, List<Segment> segments)
    {
        json.WriteStartArray(name);
        foreach (var segment in segments) Line(json, null, segment);
        json.WriteEndArray();
    }

    /// <summary>Writes a segment without line breaks inside, so that the text stays readable.</summary>
    private static void Line(Utf8JsonWriter json, string? name, Segment segment)
    {
        if (name is not null) json.WriteStartArray(name);
        else json.WriteStartArray();
        json.WriteStringValue(segment.Id);
        foreach (var element in segment.Elements)
        {
            if (element.Simple is { } simple)
            {
                json.WriteStringValue(simple);
                continue;
            }
            if (element.IsRepeated)
            {
                json.WriteStartObject();
                json.WriteStartArray(Repeats);
            }
            foreach (var one in element.Repetitions)
                if (one.Length == 1) json.WriteStringValue(one[0]);
                else
                {
                    json.WriteStartArray();
                    foreach (var component in one) json.WriteStringValue(component);
                    json.WriteEndArray();
                }
            if (element.IsRepeated)
            {
                json.WriteEndArray();
                json.WriteEndObject();
            }
        }
        json.WriteEndArray();
    }

    private static void Write(Utf8JsonWriter json, MapLevel level, MapItem item)
    {
        json.WriteStartObject();
        for (int at = 0; at < level.Fields.Count; at++) json.WriteString(level.Fields[at], item.Fields[at]);
        for (int at = 0; at < level.Loops.Count; at++)
        {
            json.WriteStartArray(level.Loops[at].Name);
            foreach (var one in item.Loops[at]) Write(json, level.Loops[at], one);
            json.WriteEndArray();
        }
        json.WriteEndObject();
    }

    internal static JsonDocument Parse(string text)
    {
        if (text.Length > Limits.Characters * 4L) throw new InvalidDataException($"The JSON text is longer than {Limits.Characters * 4L} characters.");
        try { return JsonDocument.Parse(text); }
        catch (JsonException error) { throw new InvalidDataException($"The JSON text is not valid. See line {error.LineNumber + 1}."); }
    }

    /// <summary>Reads the form that Write creates. An unknown name is an error, so that no part is lost by a typing mistake.</summary>
    internal static EdiDocument Read(JsonElement root, EdiFormat format, EdiMap[] maps)
    {
        var document = new EdiDocument(format, []);
        Known(root, "", "format", "interchanges");
        var name = format == EdiFormat.X12 ? "X12" : "EDIFACT";
        if (root.TryGetProperty("format", out var given) && !(given.ValueKind == JsonValueKind.String && given.ValueEquals(name)))
            throw Error("format", $"must be {name} for this activity");
        foreach (var (one, path) in Items(root, "", "interchanges"))
        {
            Known(one, path, "delimiters", "header", "segments", "groups", "trailer");
            var interchange = new Interchange
            {
                Delimiters = one.TryGetProperty("delimiters", out var delimiters) ? ReadDelimiters(delimiters, path + ".delimiters", format) : Delimiters.Default(format),
                Header = Header(one, path), Trailer = Optional(one, path, "trailer")
            };
            if (one.TryGetProperty("segments", out _))
            {
                if (format == EdiFormat.Edifact) throw Error(path + ".segments", "is only possible in X12");
                interchange.Segments = Segments(one, path);
            }
            foreach (var (part, at) in Items(one, path, "groups"))
            {
                Known(part, at, "header", "transactions", "trailer");
                var group = new Group { Header = Optional(part, at, "header"), Trailer = Optional(part, at, "trailer") };
                interchange.Groups.Add(group);
                foreach (var (item, place) in Items(part, at, "transactions"))
                {
                    Known(item, place, "header", "segments", "data", "trailer");
                    var transaction = new Transaction { Header = Header(item, place), Trailer = Optional(item, place, "trailer") };
                    if (item.TryGetProperty("data", out var data))
                    {
                        if (item.TryGetProperty("segments", out _)) throw Error(place, "has both 'segments' and 'data'");
                        var map = maps.FirstOrDefault(map => map.Matches(format, transaction.Header)) ?? throw Error(place, "has 'data', but Map has no map for its transaction");
                        transaction.Segments = MapWriter.Write(map, ReadItem(data, map.Root, place + ".data"));
                    }
                    else transaction.Segments = Segments(item, place);
                    group.Transactions.Add(transaction);
                }
            }
            document.Interchanges.Add(interchange);
        }
        return document;
    }

    /// <summary>Reads values by the names of a map.</summary>
    internal static MapItem ReadItem(JsonElement json, MapLevel level, string path)
    {
        if (json.ValueKind != JsonValueKind.Object) throw Error(path, "must be a JSON object");
        var item = new MapItem(level);
        var seen = new HashSet<string>();
        foreach (var one in json.EnumerateObject())
        {
            if (!seen.Add(one.Name)) throw Error(path, $"has '{one.Name}' twice");
            int field = level.Fields.IndexOf(one.Name), loop = field < 0 ? level.Loops.FindIndex(known => known.Name == one.Name) : -1;
            if (field >= 0) item.Fields[field] = ReadValue(one.Value, $"{path}.{one.Name}");
            else if (loop < 0) throw Error(path, $"has '{one.Name}', which the map does not have at this place");
            else if (one.Value.ValueKind != JsonValueKind.Null)
                item.Loops[loop].AddRange(Items(json, path, one.Name).Select(row => ReadItem(row.Item, level.Loops[loop], row.Path)));
        }
        return item;
    }

    private static string? ReadValue(JsonElement value, string path) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => String(value, path),
        // The exact digits. EDI has no exponents.
        JsonValueKind.Number when value.GetRawText() is var text && !text.Contains('e') && !text.Contains('E') => text,
        JsonValueKind.Number => throw Error(path, "is a number with an exponent. Write it as text"),
        _ => throw Error(path, "must be a text or a number")
    };

    private static Delimiters ReadDelimiters(JsonElement json, string path, EdiFormat format)
    {
        string[] both = ["element", "component", "segment", "repetition", "lineBreak", "endsWithLineBreak"];
        Known(json, path, format == EdiFormat.X12 ? both : [.. both, "release", "decimal", "una", "unaLineBreak"]);
        var standard = Delimiters.Default(format);
        return new Delimiters(One("element", standard.Element)!.Value, One("component", standard.Component)!.Value, One("segment", standard.Segment)!.Value)
        {
            Repetition = One("repetition", null, optional: true), Release = One("release", standard.Release, optional: true),
            Decimal = One("decimal", standard.Decimal)!.Value, HasUna = Flag("una"), UnaLineBreak = Break("unaLineBreak"),
            LineBreak = Break("lineBreak"), EndsWithLineBreak = Flag("endsWithLineBreak")
        };

        char? One(string name, char? standard, bool optional = false) => !json.TryGetProperty(name, out var value) ? standard
            : optional && value.ValueKind == JsonValueKind.Null ? null
            : value.ValueKind == JsonValueKind.String && String(value, path) is [var one] ? one : throw Error($"{path}.{name}", "must be one character");
        bool Flag(string name) => json.TryGetProperty(name, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false, _ => throw Error($"{path}.{name}", "must be true or false")
        };
        string Break(string name) => !json.TryGetProperty(name, out var value) ? ""
            : value.ValueKind == JsonValueKind.String && String(value, path) is "" or "\r" or "\n" or "\r\n" ? value.GetString()! : throw Error($"{path}.{name}", "must be a line break or empty");
    }

    private static Segment Header(JsonElement json, string path) => Optional(json, path, "header") ?? throw Error(path, "needs 'header'");

    private static Segment? Optional(JsonElement json, string path, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadSegment(value, $"{path}.{name}") : null;

    private static List<Segment> Segments(JsonElement json, string path) =>
        Items(json, path, "segments").Select(one => ReadSegment(one.Item, one.Path)).ToList();

    private static Segment ReadSegment(JsonElement json, string path)
    {
        if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() == 0 || json[0].ValueKind != JsonValueKind.String)
            throw Error(path, "must be an array that starts with the segment identifier");
        return new Segment(0, String(json[0], path), json.EnumerateArray().Skip(1).Select((one, at) => ReadElement(one, $"{path}[{at + 1}]")).ToArray());
    }

    private static Element ReadElement(JsonElement json, string path)
    {
        if (json.ValueKind == JsonValueKind.Array) return new Element([Components(json, path)]);
        if (json.ValueKind != JsonValueKind.Object) return new Element(ReadValue(json, path) ?? "");
        Known(json, path, Repeats);
        var repetitions = Items(json, path, Repeats).Select(one => one.Item.ValueKind == JsonValueKind.Array
            ? Components(one.Item, one.Path) : [ReadValue(one.Item, one.Path) ?? ""]).ToArray();
        return repetitions.Length > 0 ? new Element(repetitions) : throw Error(path, "has no repetitions");
    }

    private static string[] Components(JsonElement json, string path) => json.GetArrayLength() > 0
        ? json.EnumerateArray().Select((one, at) => ReadValue(one, $"{path}[{at}]") ?? "").ToArray() : throw Error(path, "has no components");

    private static IEnumerable<(JsonElement Item, string Path)> Items(JsonElement json, string path, string name)
    {
        var place = path.Length > 0 ? $"{path}.{name}" : name;
        return json.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select((one, at) => (one, $"{place}[{at}]")) : throw Error(place, "must be an array");
    }

    private static string String(JsonElement value, string path)
    {
        try { return value.GetString()!; }
        catch (InvalidOperationException) { throw Error(path, "contains half of a character"); }
    }

    private static void Known(JsonElement json, string path, params string[] names)
    {
        if (json.ValueKind != JsonValueKind.Object) throw Error(path, "must be a JSON object");
        var seen = new HashSet<string>();
        foreach (var one in json.EnumerateObject())
            if (!names.Contains(one.Name) || !seen.Add(one.Name))
                throw Error(path, $"has a name that is unknown or occurs twice. Known names are {string.Join(", ", names)}");
    }

    private static InvalidDataException Error(string path, string message) => new($"The JSON {(path.Length > 0 ? $"at {path} " : "")}{message}.");
}
