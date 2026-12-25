using System.Activities;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Governance.Activities;

/// <summary>What counts as AI use, and what one use costs in UiPath units.</summary>
/// <param name="Name">Name of the group in reports. It comes from the catalog and never from a workflow.</param>
/// <param name="HostIn">Input with a URL. Only calls to a listed host count.</param>
/// <param name="AgentIn">Input with a process name. Only the listed agents count.</param>
/// <param name="ConnectorIn">Property with the design of an Integration Service step, which names its connector.</param>
internal sealed record AiEntry(string Name, string Kind, IReadOnlyDictionary<string, decimal> Units,
    string? HostIn = null, string? AgentIn = null, string? ConnectorIn = null);

/// <summary>
/// The versioned lists in the Data folder with the additions of a project and the replacements of an operator.
/// docs/telemetry/ai-usage/catalog/1.0.0.schema.json describes the format.
/// </summary>
internal sealed class AiCatalog
{
    internal const string ConnectorKind = "connector";
    private static readonly string[] Kinds = ["genai", "document", "model", "agent", "tool"];
    private const int MaxDesign = 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private static readonly Lazy<AiCatalog> BuiltIn = new(static () =>
        new AiCatalog().With(Resource("ai-activities.json"), replace: true).With(Resource("llm-hosts.json"), replace: true));

    internal static AiCatalog Default => BuiltIn.Value;

    private readonly Dictionary<string, AiEntry?> _activities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AiEntry?> _connectors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _agents = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyDictionary<string, AiEntry?> Activities => _activities;
    internal IEnumerable<string> Hosts => _hosts.Where(static host => host.Value).Select(static host => host.Key);

    /// <summary>A unit code of UiPath or a currency code.</summary>
    internal static bool IsCode(string text) => Regex.IsMatch(text, @"\A[A-Za-z][A-Za-z0-9_]{1,15}\z");

    internal static string Resource(string name)
    {
        using var stream = typeof(AiCatalog).Assembly.GetManifestResourceStream("Super.Governance.Activities.Data." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <param name="text">JSON with any of the sections. An entry of null stops counting.</param>
    /// <param name="replace">False if an entry that is already here must stay as it is.</param>
    /// <exception cref="FormatException">The text is not a valid catalog. The message does not repeat it.</exception>
    internal AiCatalog With(string? text, bool replace)
    {
        if (string.IsNullOrWhiteSpace(text)) return this;
        var result = new AiCatalog();
        Copy(_activities, result._activities);
        Copy(_connectors, result._connectors);
        Copy(_hosts, result._hosts);
        result._agents.UnionWith(_agents);
        try
        {
            using var document = JsonDocument.Parse(text);
            foreach (var section in document.RootElement.EnumerateObject())
            {
                switch (section.Name)
                {
                    case "activities": Read(section.Value, result._activities, static item => Entry(item, activity: true)); break;
                    case "connectors": Read(section.Value, result._connectors, static item => Entry(item, activity: false)); break;
                    case "hosts": Read(section.Value, result._hosts, Host); break;
                    case "agents":
                        foreach (var name in section.Value.EnumerateArray())
                            result._agents.Add(name.GetString() is { Length: > 0 } agent ? agent : throw new FormatException());
                        break;
                    case "$schema" or "version": break;
                    default: throw new FormatException();
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw new FormatException("Use {\"activities\": {\"Company.Activities.AskModel\": {\"kind\": \"model\", \"units\": {\"AIU\": 1}}}}. " +
                "The other sections are connectors, hosts and agents.");
        }
        return result;

        void Read<T>(JsonElement section, Dictionary<string, T> target, Func<JsonProperty, T> create)
        {
            foreach (var item in section.EnumerateObject())
            {
                if (item.Name.Length is 0 or > 512) throw new FormatException();
                var value = create(item);
                if (replace) target[item.Name] = value;
                else target.TryAdd(item.Name, value);
            }
        }

        static void Copy<T>(Dictionary<string, T> from, Dictionary<string, T> to)
        {
            foreach (var (key, value) in from) to.Add(key, value);
        }
    }

    private static bool Host(JsonProperty item)
    {
        if (!Regex.IsMatch(item.Name, @"\A[A-Za-z0-9*]([A-Za-z0-9.*-]*[A-Za-z0-9])?(:[0-9]{1,5})?\z") || !Regex.IsMatch(item.Name, "[A-Za-z0-9]{2}"))
            throw new FormatException();
        if (item.Value.ValueKind == JsonValueKind.Null) return false;
        foreach (var field in item.Value.EnumerateObject())
            if (field.Name is not ("provider" or "verified" or "source")) throw new FormatException();
        return true;
    }

    private static AiEntry? Entry(JsonProperty item, bool activity)
    {
        if (item.Value.ValueKind == JsonValueKind.Null) return null;
        string? kind = null, host = null, agent = null, connector = null;
        var units = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var field in item.Value.EnumerateObject())
        {
            switch (field.Name)
            {
                case "kind": kind = field.Value.GetString(); break;
                case "units":
                    foreach (var unit in field.Value.EnumerateObject())
                        if (!IsCode(unit.Name) || !unit.Value.TryGetDecimal(out decimal cost) || cost < 0 ||
                            !units.TryAdd(unit.Name.ToUpperInvariant(), cost)) throw new FormatException();
                    break;
                case "hostIn" when activity: host = Property(field.Value); break;
                case "agentIn" when activity: agent = Property(field.Value); break;
                case "connectorIn" when activity: connector = Property(field.Value); break;
                case "verified" or "source": break;
                default: throw new FormatException();
            }
        }
        if (!Kinds.Contains(kind) && !(connector != null && kind == ConnectorKind)) throw new FormatException();
        return new(item.Name, kind!, units, host, agent, connector);

        static string Property(JsonElement value) => value.GetString() is { Length: > 0 } name ? name : throw new FormatException();
    }

    /// <summary>What a step of a workflow counts as, judged by its design. Null if it is not AI use.</summary>
    internal AiEntry? Find(Activity activity)
    {
        var type = activity.GetType();
        if (_activities.GetValueOrDefault(SecurityActivityMap.TypeName(type)) is not { } entry) return null;
        if (entry.ConnectorIn is not { } property) return entry;
        // Every step of Integration Service has the same type. Its design is an opaque text that names the connector.
        // Any other connector, such as one for a CRM, is not AI use. The ID of the step's kind is a second way to list it.
        return Known(ConnectorKey(Text(property))) ?? Known(Text("UiPathActivityTypeId"));

        AiEntry? Known(string? key) => key == null ? null : _connectors.GetValueOrDefault(key);
        string? Text(string name) => type.GetProperty(name)?.GetValue(activity) as string;
    }

    // Base64 text of compressed JSON. UiPath does not document it, so any other content means no answer.
    internal static string? ConnectorKey(string? design)
    {
        if (string.IsNullOrEmpty(design) || design.Length > MaxDesign) return null;
        try
        {
            using var packed = new GZipStream(new MemoryStream(Convert.FromBase64String(design)), CompressionMode.Decompress);
            var buffer = new byte[MaxDesign];
            int length = 0;
            while (length < buffer.Length && packed.Read(buffer, length, buffer.Length - length) is > 0 and var read) length += read;
            var match = Regex.Match(Encoding.UTF8.GetString(buffer, 0, length), "\"ConnectorKey\"\\s*:\\s*\"([a-z0-9-]{1,128})\"",
                RegexOptions.IgnoreCase, Limit);
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or RegexMatchTimeoutException) { return null; }
    }

    /// <summary>The listed pattern for the address, or null. The address itself must not leave this method.</summary>
    internal string? HostOf(string? address)
    {
        if (address == null) return null;
        address = address.Trim();
        // HTTP Request also accepts an address without a scheme.
        if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        string port = uri.Host + ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Hosts.FirstOrDefault(pattern => FileSystemName.MatchesSimpleExpression(pattern, pattern.Contains(':') ? port : uri.Host));
    }

    internal bool IsAgent(string? process) => process != null && _agents.Contains(process.Trim());

    internal static string Validate(string? text)
    {
        if (text != null && RedactionSettings.IsAsset(text)) return string.Empty;
        try { Default.With(text, replace: true); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
    }
}
