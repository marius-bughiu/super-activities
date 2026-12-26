using System.Text.Json;

namespace Super.Edi.Activities;

/// <summary>Position of a value: element, repetition and component, each starting at 1.</summary>
internal readonly record struct ElementPath(int Element, int Repetition, int Component);

/// <summary>A segment or a loop at its place in the transaction.</summary>
internal sealed class MapEntry
{
    internal string Id = "";
    internal bool Required;
    internal (ElementPath Path, string Value)[] Fixed = [];
    /// <summary>Path and index in the fields of the level.</summary>
    internal (ElementPath Path, int Field)[] Fields = [];
    internal MapLevel? Loop;
    internal int LoopIndex;

    internal bool Matches(Segment segment) => Loop is { } loop ? loop.Entries[0].Matches(segment)
        : segment.Id == Id && Fixed.All(one => segment[one.Path.Element].Get(one.Path.Component, one.Path.Repetition) == one.Value);
}

/// <summary>The transaction or one loop. Its fields and loops become the columns and child tables of one table.</summary>
internal sealed class MapLevel
{
    internal string Name = "";
    internal List<MapEntry> Entries = [];
    internal List<string> Fields = [];
    internal List<MapLevel> Loops = [];
}

/// <summary>Values of one transaction or of one repetition of a loop, in the order of the level.</summary>
internal sealed class MapItem
{
    internal readonly string?[] Fields;
    internal readonly List<MapItem>[] Loops;

    internal MapItem(MapLevel level) =>
        (Fields, Loops) = (new string?[level.Fields.Count], level.Loops.Select(_ => new List<MapItem>()).ToArray());
}

/// <summary>
/// Description of one transaction type that the user writes. The package has none, because the dictionaries of the
/// standards are protected.
/// </summary>
internal sealed class EdiMap
{
    internal const string Key = "Key", ParentKey = "ParentKey", Interchange = "Interchange", Reference = "Reference";
    private static readonly string[] Reserved = [Key, ParentKey, Interchange, Reference];

    /// <summary>X12 transaction set identifier, or EDIFACT message type such as ORDERS or ORDERS:D:96A:UN.</summary>
    internal string Transaction = "";
    /// <summary>Third element of the ST segment, which some X12 guides require.</summary>
    internal string? Implementation;
    internal bool IgnoreUnmapped;
    internal MapLevel Root = null!;

    internal bool Matches(EdiFormat format, Segment header) => format == EdiFormat.X12
        ? header.Text(1) == Transaction && (Implementation is null || header.Text(3) == Implementation)
        : Transaction.Split(':').Select((part, at) => header[2].Get(at + 1) == part).All(same => same);

    /// <summary>Reads one map or an array of maps.</summary>
    internal static EdiMap[] Parse(string? json, EdiFormat format)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        if (json.Length > Limits.MapCharacters) throw Error("", $"is longer than {Limits.MapCharacters} characters");
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException error) { throw new ArgumentException($"The map is not valid JSON. See line {error.LineNumber + 1}.", "Map"); }
        using (document)
        {
            var root = document.RootElement;
            var maps = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().Select((one, at) => new Reader(format).Map(one, $"[{at}]")).ToArray()
                : [new Reader(format).Map(root, "")];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var level in maps.SelectMany(map => Levels(map.Root)))
                if (!names.Add(level.Name)) throw Error("", $"uses the name '{level.Name}' for two loops or transactions. Each needs its own name, because it becomes a table");
            return maps;
        }
    }

    internal static IEnumerable<MapLevel> Levels(MapLevel level) => level.Loops.SelectMany(Levels).Prepend(level);

    private static ArgumentException Error(string path, string message) => new($"The map {(path.Length > 0 ? $"at {path} " : "")}{message}.", "Map");

    private sealed class Reader
    {
        private readonly EdiFormat _format;
        private int _entries;

        internal Reader(EdiFormat format) => _format = format;

        internal EdiMap Map(JsonElement json, string path)
        {
            Known(json, path, "name", "transaction", "implementation", "ignoreUnmapped", "segments");
            var map = new EdiMap { Transaction = Text(json, "transaction", path) ?? throw Error(path, "needs 'transaction', for example 850 or ORDERS:D:96A:UN") };
            if (map.Transaction.Trim().Length == 0) throw Error(path, "has an empty 'transaction'");
            map.Implementation = Text(json, "implementation", path);
            if (map.Implementation is not null && _format != EdiFormat.X12) throw Error(path, "has 'implementation', which only X12 uses");
            map.IgnoreUnmapped = Flag(json, "ignoreUnmapped", path);
            map.Root = Level(json, path, Text(json, "name", path) ?? map.Transaction.Split(':')[0], 0);
            return map;
        }

        private MapLevel Level(JsonElement json, string path, string name, int depth)
        {
            if (depth > Limits.MapDepth) throw Error(path, $"has more than {Limits.MapDepth} loops inside each other");
            if (name.Trim().Length == 0) throw Error(path, "has an empty name");
            var level = new MapLevel { Name = name };
            if (!json.TryGetProperty("segments", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                throw Error(path, "needs 'segments' with at least one segment");
            var names = new HashSet<string>(Reserved, StringComparer.OrdinalIgnoreCase);
            foreach (var one in list.EnumerateArray())
            {
                var at = $"{path}{(path.Length > 0 ? "." : "")}segments[{level.Entries.Count}]";
                if (++_entries > Limits.MapEntries) throw Error(at, $"has more than {Limits.MapEntries} segments and loops");
                var entry = new MapEntry();
                if (one.ValueKind == JsonValueKind.Object && one.TryGetProperty("loop", out _))
                {
                    if (depth > 0 && level.Entries.Count == 0) throw Error(at, "starts a loop with another loop. The first entry must be the segment that starts the loop");
                    Known(one, at, "loop", "required", "segments");
                    var loop = Text(one, "loop", at)!;
                    AddName(loop, at);
                    (entry.Loop, entry.LoopIndex) = (Level(one, at, loop, depth + 1), level.Loops.Count);
                    level.Loops.Add(entry.Loop);
                }
                else Segment(one, at, entry, field =>
                {
                    AddName(field, at);
                    level.Fields.Add(field);
                    return level.Fields.Count - 1;
                });
                entry.Required = Flag(one, "required", at);
                level.Entries.Add(entry);
            }
            return level;

            void AddName(string added, string at)
            {
                if (added.Trim().Length == 0 || !names.Add(added))
                    throw Error(at, added.Trim().Length == 0 ? "has an empty name" : $"uses the name '{added}', which is reserved or occurs twice in this level");
            }
        }

        private void Segment(JsonElement json, string path, MapEntry entry, Func<string, int> addField)
        {
            Known(json, path, "id", "required", "fixed", "fields");
            entry.Id = Text(json, "id", path) ?? throw Error(path, "needs 'id' or 'loop'");
            if (!Activities.Segment.IsId(entry.Id, _format)) throw Error(path, "has an 'id' that is not a segment identifier");
            if (Activities.Level.Of(_format).Any(level => entry.Id == level.Header || entry.Id == level.Trailer))
                throw Error(path, $"contains {entry.Id}. Describe only the segments between the header and the trailer of the transaction");
            var used = new HashSet<ElementPath>();
            if (json.TryGetProperty("fixed", out var constants))
            {
                Object(constants, path + ".fixed");
                entry.Fixed = constants.EnumerateObject().Select(one => (Path(one.Name, path + ".fixed"),
                    one.Value.ValueKind == JsonValueKind.String && one.Value.GetString() is { Length: > 0 } text ? text
                        : throw Error(path + ".fixed", "needs texts that are not empty"))).ToArray();
            }
            if (json.TryGetProperty("fields", out var fields))
            {
                Object(fields, path + ".fields");
                entry.Fields = fields.EnumerateObject().Select(one => (Path(one.Value.ValueKind switch
                {
                    JsonValueKind.String => one.Value.GetString()!,
                    JsonValueKind.Number => one.Value.GetRawText(),
                    _ => ""
                }, path + ".fields"), addField(one.Name))).ToArray();
            }

            ElementPath Path(string text, string at)
            {
                var parsed = ParsePath(text) ?? throw Error(at, "has a position that is not valid. Use 3, 3.2 for a component or 3[2].1 for a repetition");
                return used.Add(parsed) ? parsed : throw Error(at, "uses the same position twice");
            }
        }

        private static ElementPath? ParsePath(string text)
        {
            var match = System.Text.RegularExpressions.Regex.Match(text, @"\A([0-9]{1,3})(?:\[([0-9]{1,3})\])?(?:\.([0-9]{1,3}))?\z");
            if (!match.Success) return null;
            int Number(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].ValueSpan) : 1;
            var path = new ElementPath(Number(1), Number(2), Number(3));
            return path is { Element: > 0, Repetition: > 0, Component: > 0 } ? path : null;
        }

        private static void Object(JsonElement json, string path)
        {
            if (json.ValueKind != JsonValueKind.Object) throw Error(path, "must be a JSON object");
        }

        private static void Known(JsonElement json, string path, params string[] names)
        {
            Object(json, path);
            var seen = new HashSet<string>();
            foreach (var one in json.EnumerateObject())
                if (!names.Contains(one.Name) || !seen.Add(one.Name))
                    throw Error(path, $"has '{one.Name}', which is unknown or occurs twice. Known names are {string.Join(", ", names)}");
        }

        private static string? Text(JsonElement json, string name, string path) => !json.TryGetProperty(name, out var value) ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString() : throw Error(path, $"needs a text in '{name}'");

        private static bool Flag(JsonElement json, string name, string path) => json.TryGetProperty(name, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Error(path, $"needs true or false in '{name}'")
        };
    }
}
