using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Super.Shared;

/// <summary>Limits for a YAML text. The strict form is the subset for configuration files.</summary>
/// <param name="MaxDepth">Nested mappings and sequences.</param>
/// <param name="MaxNodes">Keys and values of all documents, counted again for each alias and merge key.</param>
/// <param name="MaxText">Characters of all keys and values, counted again for each alias and merge key.</param>
/// <param name="Strict">Reject null, anchors, all tags, nested sequences and keys such as true.</param>
internal sealed record YamlLimits(int MaxDepth, int MaxNodes, long MaxText, bool Strict = false);

/// <summary>
/// Converts YAML to JSON from parser events. It never creates a .NET type that a document names.
/// The message of a FormatException continues a sentence and never quotes the document.
/// </summary>
internal sealed class YamlJson
{
    private const string Core = "tag:yaml.org,2002:";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // A mapping or sequence and its end, or a scalar or alias. End is the index after the node.
    private readonly record struct Node(ParsingEvent Event, int End, int Target);

    private readonly YamlLimits _limits;
    private readonly List<Node> _nodes = [];
    private readonly List<int> _documents = [];
    private int _visited;
    private long _text;

    private YamlJson(YamlLimits limits) => _limits = limits;

    /// <summary>Number of documents in the text.</summary>
    internal int Count => _documents.Count;

    /// <summary>Reads all documents and checks tags, anchors and limits.</summary>
    internal static YamlJson Read(TextReader text, YamlLimits limits, CancellationToken cancellation = default)
    {
        var result = new YamlJson(limits);
        try { result.Load(new Parser(text), cancellation); }
        catch (YamlException error) { throw Fail("is not valid YAML", error.Start); }
        return result;
    }

    /// <summary>Writes one document as JSON.</summary>
    internal void Write(Utf8JsonWriter writer, int document, CancellationToken cancellation = default)
    {
        Emit(_documents[document], 1);

        void Emit(int index, int depth)
        {
            var (value, end, target) = _nodes[index];
            Budget(value, value is Scalar { Value.Length: var length } ? length : 0, cancellation);
            switch (value)
            {
                case AnchorAlias:
                    Emit(target, depth);
                    break;
                case Scalar scalar:
                    WriteScalar(scalar);
                    break;
                case MappingStart:
                    Deeper(value, depth);
                    writer.WriteStartObject();
                    foreach (var (name, item) in Members(index, end, 0, cancellation))
                    {
                        writer.WritePropertyName(name);
                        Emit(item, depth + 1);
                    }
                    writer.WriteEndObject();
                    break;
                default:
                    Deeper(value, depth);
                    writer.WriteStartArray();
                    for (int item = index + 1; item < end - 1; item = _nodes[item].End)
                    {
                        if (_limits.Strict && _nodes[item].Event is not Scalar) throw Fail("has a list inside a list", _nodes[item].Event.Start);
                        Emit(item, depth + 1);
                    }
                    writer.WriteEndArray();
                    break;
            }
        }

        void WriteScalar(Scalar scalar)
        {
            CheckText(scalar);
            switch (KindOf(scalar))
            {
                case JsonValueKind.Null when _limits.Strict: throw Fail("has a null value", scalar.Start);
                case JsonValueKind.Null: writer.WriteNullValue(); break;
                case JsonValueKind.True: writer.WriteBooleanValue(true); break;
                case JsonValueKind.False: writer.WriteBooleanValue(false); break;
                // The raw text keeps every digit of the number.
                case JsonValueKind.Number: writer.WriteRawValue(scalar.Value); break;
                default: writer.WriteStringValue(scalar.Value); break;
            }
        }
    }

    // Counts every step that aliases and merge keys can repeat, also one that writes nothing.
    // A few lines could otherwise ask for unlimited work. Without them a text stays within the limits of Load.
    private void Budget(ParsingEvent at, int characters, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (++_visited > _limits.MaxNodes || (_text += characters) > _limits.MaxText)
            throw Fail("is too large after its aliases and merge keys are resolved", at.Start);
    }

    private void Deeper(ParsingEvent at, int depth)
    {
        if (depth > _limits.MaxDepth) throw Fail($"has more than {_limits.MaxDepth} levels", at.Start);
    }

    private void Load(Parser parser, CancellationToken cancellation)
    {
        var open = new Stack<int>();
        var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
        int count = 0;
        while (parser.MoveNext())
        {
            cancellation.ThrowIfCancellationRequested();
            var item = parser.Current!;
            switch (item)
            {
                case DocumentStart:
                    anchors.Clear();
                    _documents.Add(_nodes.Count);
                    break;
                case NodeEvent or AnchorAlias:
                    if (++count > _limits.MaxNodes) throw Fail($"has more than {_limits.MaxNodes} keys and values", item.Start);
                    int index = _nodes.Count, target = -1;
                    if (item is AnchorAlias alias)
                    {
                        if (_limits.Strict) throw Fail("has an alias", item.Start);
                        // The target of an unfinished node is the node itself.
                        if (!anchors.TryGetValue(alias.Value.Value, out target) || _nodes[target].End == 0)
                            throw Fail("has an alias without a finished anchor before it", item.Start);
                    }
                    else if (item is NodeEvent node)
                    {
                        CheckTag(node);
                        if (!node.Anchor.IsEmpty)
                        {
                            if (_limits.Strict) throw Fail("has an anchor", item.Start);
                            anchors[node.Anchor.Value] = index;
                        }
                    }
                    bool nested = item is MappingStart or SequenceStart;
                    _nodes.Add(new(item, nested ? 0 : index + 1, target));
                    if (!nested) break;
                    open.Push(index);
                    Deeper(item, open.Count);
                    break;
                case MappingEnd or SequenceEnd:
                    // The end takes a slot too, so that the index after it starts the next node. It is no key or value.
                    _nodes.Add(new(item, _nodes.Count + 1, -1));
                    int start = open.Pop();
                    _nodes[start] = _nodes[start] with { End = _nodes.Count };
                    break;
            }
        }
    }

    // Lists the keys of a mapping in order. Its own keys win over the ones of a merge key (<<).
    private List<KeyValuePair<string, int>> Members(int index, int end, int merges, CancellationToken cancellation)
    {
        var members = new List<KeyValuePair<string, int>>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<int>();
        for (int key = index + 1, item; key < end - 1; key = _nodes[item].End)
        {
            item = _nodes[key].End;
            var named = Resolve(key);
            if (_nodes[named].Event is not Scalar name) throw Fail("has a key that is not a single value", _nodes[key].Event.Start);
            Budget(name, name.Value.Length, cancellation);
            CheckText(name);
            bool plain = name.Style == ScalarStyle.Plain && name.Tag.IsEmpty;
            if (plain && name.Value == "<<" && !_limits.Strict)
            {
                merged.Add(item);
                continue;
            }
            if (KindOf(name) == JsonValueKind.Null || _limits.Strict && KindOf(name) is JsonValueKind.True or JsonValueKind.False)
                throw Fail("has a key without a usable name", name.Start);
            if (!names.Add(name.Value)) throw Fail("has the same key twice in one mapping", name.Start);
            members.Add(new(name.Value, item));
        }
        foreach (int item in merged) Merge(item, list: true);
        return members;

        void Merge(int item, bool list)
        {
            int source = Resolve(item);
            var value = _nodes[source].Event;
            Budget(value, 0, cancellation);
            if (value is SequenceStart && list)
            {
                for (int one = source + 1; one < _nodes[source].End - 1; one = _nodes[one].End) Merge(one, list: false);
                return;
            }
            if (value is not MappingStart || merges >= 8) throw Fail("has a merge key (<<) that is not a mapping or is nested too deeply", value.Start);
            foreach (var member in Members(source, _nodes[source].End, merges + 1, cancellation))
            {
                Budget(value, member.Key.Length, cancellation);
                if (names.Add(member.Key)) members.Add(member);
            }
        }
    }

    private int Resolve(int index) => _nodes[index].Event is AnchorAlias ? _nodes[index].Target : index;

    private void CheckTag(NodeEvent node)
    {
        if (node.Tag.IsEmpty) return;
        string tag = node.Tag.Value;
        bool known = tag == "!" || node switch
        {
            Scalar => tag is Core + "str" or Core + "int" or Core + "float" or Core + "bool" or Core + "null",
            MappingStart => tag == Core + "map",
            _ => tag == Core + "seq"
        };
        if (_limits.Strict || !known) throw Fail("has a tag that is not allowed. Super never creates a type that a document names", node.Start);
    }

    private static JsonValueKind KindOf(Scalar scalar)
    {
        string tag = scalar.Tag.IsEmpty ? "" : scalar.Tag.Value;
        if (tag is "!" or Core + "str" || tag.Length == 0 && scalar.Style != ScalarStyle.Plain) return JsonValueKind.String;
        // The core schema of YAML 1.2 allows these spellings only, so tRuE is text.
        // Text such as 007, 0x1F, 1_000 or .5 would change as a JSON number. It stays text.
        var kind = scalar.Value switch
        {
            "" or "~" or "null" or "Null" or "NULL" => JsonValueKind.Null,
            "true" or "True" or "TRUE" => JsonValueKind.True,
            "false" or "False" or "FALSE" => JsonValueKind.False,
            _ => Regex.IsMatch(scalar.Value, @"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z") ? JsonValueKind.Number : JsonValueKind.String
        };
        if (tag.Length == 0) return kind;
        bool matches = tag[Core.Length..] switch
        {
            "null" => kind == JsonValueKind.Null,
            "bool" => kind is JsonValueKind.True or JsonValueKind.False,
            "int" => kind == JsonValueKind.Number && scalar.Value.AsSpan().IndexOfAny('.', 'e', 'E') < 0,
            _ => kind == JsonValueKind.Number
        };
        return matches ? kind : throw Fail("has a value that does not match its tag", scalar.Start);
    }

    // The JSON writer would replace half of a surrogate pair without an error.
    private static void CheckText(Scalar scalar)
    {
        try { Utf8.GetByteCount(scalar.Value); }
        catch (EncoderFallbackException) { throw Fail("has text that is not valid Unicode", scalar.Start); }
    }

    private static FormatException Fail(string problem, in Mark at) => new($"{problem} (line {at.Line}, column {at.Column}).");
}
