using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Super.Config.Activities;

internal static class StructuredLayer
{
    private const int MaxBytes = 256 * 1024;
    private const int MaxDepth = 8;
    private const int MaxNodes = 4096;
    private const int MaxKeys = 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = MaxDepth };

    internal static Dictionary<string, string> Read(Stream input, bool yaml)
    {
        try
        {
            // Do not rely on Length or seekability. Read one extra byte to detect truncation.
            using var reader = new BinaryReader(input, Utf8, leaveOpen: true);
            byte[] data = reader.ReadBytes(MaxBytes + 1);
            if (data.Length > MaxBytes) throw new FormatException();
            string text = Utf8.GetString(data);
            if (text.StartsWith('\uFEFF')) text = text[1..];
            if (text.Contains('\0')) throw new FormatException();
            using var document = yaml ? Yaml(text) : JsonDocument.Parse(text, Options);
            return Flatten(document.RootElement);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Even an inner exception can include a source path, key, value or parser excerpt.
            throw new FormatException("Invalid or unreadable configuration layer. Check the file format, keys and limits.");
        }
    }

    private static Dictionary<string, string> Flatten(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var leaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int nodes = 0;
        Visit(root, "");
        // Detect a scalar masquerading as a branch regardless of declaration order.
        foreach (string key in leaves)
            for (int i = key.IndexOf('.'); i >= 0; i = key.IndexOf('.', i + 1))
                if (leaves.Contains(key[..i])) throw new FormatException();
        return result;

        // A null path validates the contents of an array without turning each item
        // into a setting. Preserve the array as JSON for the shared typed resolver.
        void Visit(JsonElement value, string? path)
        {
            if (++nodes > MaxNodes || value.ValueKind == JsonValueKind.Null) throw new FormatException();
            if (value.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var member in value.EnumerateObject())
                {
                    string name = member.Name;
                    // A field inside an array cannot be bound independently.
                    // Do not turn recognized credential fields into JSON text.
                    if (path == null && ValueRedaction.Default.IsSensitiveName(name)) throw new FormatException();
                    if (!names.Add(name) || !MachineConfiguration.ValidKey(name) ||
                        name.EndsWith('.') || name.Contains("..", StringComparison.Ordinal)) throw new FormatException();
                    string? key = path switch { null => null, "" => name, _ => path + "." + name };
                    if (key != null && !MachineConfiguration.ValidKey(key)) throw new FormatException();
                    Visit(member.Value, key);
                }
                if (path is { Length: > 0 } && names.Count == 0) throw new FormatException();
                return;
            }

            if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Visit(item, null);
            string? scalar = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (scalar?.Contains('\0') == true) throw new FormatException();
            if (path == null) return;
            if (result.Count >= MaxKeys || !leaves.Add(path)) throw new FormatException();
            result.Add(path, scalar ?? (value.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Serialize(value) : value.GetRawText()));
        }
    }

    // Consume a small YAML subset as events. Never bind a CLR type, follow an
    // alias or merge a mapping. The same key and value checks then apply to both formats.
    private static JsonDocument Yaml(string text)
    {
        using var source = new StringReader(text);
        var parser = new Parser(source);
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        int nodes = 0;
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        Map(1);
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        writer.Flush();
        return JsonDocument.Parse(buffer.ToArray(), Options);

        T Node<T>() where T : NodeEvent
        {
            var node = parser.Consume<T>();
            // A mapping can add at most one key event per value.
            if (++nodes > 2 * MaxNodes || !node.Anchor.IsEmpty || !node.Tag.IsEmpty) throw new FormatException();
            return node;
        }

        void Map(int depth)
        {
            if (depth > MaxDepth) throw new FormatException();
            Node<MappingStart>();
            writer.WriteStartObject();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = Node<Scalar>();
                if (key.Style == ScalarStyle.Plain && (Null(key.Value) || bool.TryParse(key.Value, out _)))
                    throw new FormatException();
                writer.WritePropertyName(key.Value);
                if (parser.Current is MappingStart) Map(depth + 1);
                else if (parser.Current is SequenceStart)
                {
                    if (depth == MaxDepth) throw new FormatException();
                    Node<SequenceStart>();
                    writer.WriteStartArray();
                    while (!parser.TryConsume<SequenceEnd>(out _)) WriteScalar();
                    writer.WriteEndArray();
                }
                else WriteScalar();
            }
            writer.WriteEndObject();
        }

        void WriteScalar()
        {
            var scalar = Node<Scalar>();
            string value = scalar.Value;
            // Do not let the JSON writer silently substitute a malformed escaped surrogate.
            Utf8.GetByteCount(value);
            if (scalar.Style == ScalarStyle.Plain)
            {
                if (Null(value)) throw new FormatException();
                if (bool.TryParse(value, out bool flag))
                {
                    writer.WriteBooleanValue(flag);
                    return;
                }
                // Identify JSON numbers without converting to floating point or changing precision.
                if (Regex.IsMatch(value, @"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z"))
                {
                    writer.WriteRawValue(value);
                    return;
                }
            }
            writer.WriteStringValue(value);
        }

        static bool Null(string value) =>
            value.Length == 0 || value == "~" || value.Equals("null", StringComparison.OrdinalIgnoreCase);
    }
}
