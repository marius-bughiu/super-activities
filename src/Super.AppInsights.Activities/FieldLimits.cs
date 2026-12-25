using System.Security.Cryptography;
using System.Text;
using Super.Extensions;

namespace Super.AppInsights.Activities;

/// <summary>
/// Shortens the fields of one item before Azure Monitor does. The exporter cuts a value without a trace, drops a
/// dimension whose key is too long and does not check the name of an event. Text is already redacted here.
/// </summary>
internal sealed class FieldLimits
{
    // The constants of Azure.Monitor.OpenTelemetry.Exporter 1.10.0 (SchemaConstants.cs). Where Microsoft documents
    // a limit of the service, it is the same: 150 for keys, 8,192 for values, 256 KB for the content of generative AI
    // and 32,768 for messages.
    internal const int Key = 150, Value = 8192, AiContent = 256 * 1024, EventName = 512, Name = 1024, Role = 256, Message = 32768, Links = 100;
    internal const string LengthSuffix = ".length";
    private const string Unclosed = "...[";

    // The exporter compares the exact names. Under a prefix they have the limit of every other value.
    private static readonly HashSet<string> _aiContent = new(StringComparer.Ordinal)
    {
        "gen_ai.input.messages", "gen_ai.output.messages", "gen_ai.system_instructions", "gen_ai.tool.definitions",
        "gen_ai.tool.call.arguments", "gen_ai.tool.call.result", "gen_ai.evaluation.explanation",
    };

    private List<(string Key, int Length)>? _lengths;

    /// <summary>Fields of this item that arrive shortened, also by the framework's own limit on values.</summary>
    internal int Count { get; private set; }

    /// <summary>Shorten the text of a column. Super's own prefix keeps its length apart from the user's dimensions.</summary>
    internal string Column(string column, string text, int limit)
    {
        var result = Cut(text, limit, out int? length);
        if (length is { } characters) Shortened(TelemetrySchema.Prefix + column, characters);
        return result;
    }

    /// <summary>Account for the role that the exporter adds to the item. <see cref="CloudRole.Resource"/> shortens it.</summary>
    internal void Add(CloudRole role)
    {
        Column("cloud_RoleName", role.Name, Role);
        Column("cloud_RoleInstance", role.Instance, Role);
        if (role.Version != null) Column("application_Version", role.Version, Name);
    }

    /// <summary>The exporter sends the first links only.</summary>
    internal IEnumerable<SpanLink> First(IReadOnlyList<SpanLink> links)
    {
        if (links.Count <= Links) return links;
        Shortened(TelemetrySchema.Prefix + "links", links.Count);
        return links.Take(Links);
    }

    /// <summary>
    /// The dimensions as they are sent, with the length of each shortened field. Call this last. A dimension of the
    /// user keeps its value if it has the name of a length, and the marker still says the number.
    /// </summary>
    internal Dictionary<string, object?> Dimensions(IEnumerable<KeyValuePair<string, object?>> source)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in source)
        {
            var name = ShortKey(key);
            if (!ReferenceEquals(name, key)) Count++;
            if (value is not string text)
            {
                result[name] = value;
                continue;
            }
            result[name] = Cut(text, _aiContent.Contains(name) ? AiContent : Value, out int? length);
            if (length is { } characters) Shortened(name, characters);
        }
        if (_lengths != null)
            foreach (var (key, length) in _lengths) result.TryAdd(key, length);
        return result;
    }

    private void Shortened(string name, int length)
    {
        Count++;
        // Azure accepts this key, but not with the suffix. The value keeps its key, and queries still find the suffix.
        if (name.Length + LengthSuffix.Length > Key) name = ShortForm(name);
        (_lengths ??= []).Add((name + LengthSuffix, length));
    }

    private static string ShortKey(string key) => key.Length <= Key ? key : ShortForm(key);

    // Two keys with the same beginning stay apart, and a key has the same short form in every job.
    private static string ShortForm(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 8).ToLowerInvariant();
        // Leaves room for the suffix, so the length of the value is always at the short key plus .length.
        int room = Key - LengthSuffix.Length - Unclosed.Length - hash.Length - 1;
        return $"{key[..ValueRedaction.CutAt(key, room)]}{Unclosed}{hash}]";
    }

    internal static string Cut(string text, int limit) => Cut(text, limit, out _);

    private static string Cut(string text, int limit, out int? length)
    {
        // The framework can have shortened the value before. The number is then the one in its marker.
        length = ValueRedaction.OriginalLength(text);
        if (text.Length <= limit) return text;
        int room = text.Length;
        if (length != null) room -= ValueRedaction.CutMarker(length.Value).Length;
        length ??= text.Length;
        var marker = ValueRedaction.CutMarker(length.Value);
        return text[..ValueRedaction.CutAt(text, Math.Min(room, limit - marker.Length))] + marker;
    }
}
