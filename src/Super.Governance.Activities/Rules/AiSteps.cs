using System.Text.Json;
using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Finds the AI steps of a workflow with the lists that also count AI usage at run time. Studio can load the rules without the
// runtime packages, so this reads the two files itself. The settings of a project can extend the lists only at run time.
internal static class AiSteps
{
    // It reports its own calls, so the lists for the counter do not have it.
    private const string CodingAgent = "Super.CodingAgents.Activities.RunCodingAgent";

    private sealed record Entry(string Kind, string? HostIn, string? ConnectorIn);

    private static readonly Lazy<(Dictionary<string, Entry> Activities, Dictionary<string, Entry> Connectors, string[] Hosts)> Lists = new(static () =>
    {
        using var steps = Open("ai-activities.json");
        using var hosts = Open("llm-hosts.json");
        return (Read(steps, "activities", StringComparer.Ordinal), Read(steps, "connectors", StringComparer.OrdinalIgnoreCase),
            hosts.RootElement.GetProperty("hosts").EnumerateObject().Select(item => item.Name).ToArray());
    });

    // The kind of the step, such as model or agent, or null for any other activity. Run Job can start any process, so it is not listed.
    internal static string? Kind(WorkflowScan scan, IActivityModel activity)
    {
        string type = AnalyzerModels.TypeName(activity);
        if (type == CodingAgent)
            return "agent";
        var (activities, connectors, hosts) = Lists.Value;
        if (!activities.TryGetValue(type, out var entry) || entry.HostIn is { } address && !IsHost(address))
            return null;
        // Every step of Integration Service has the same type. Its design names the connector.
        return entry.ConnectorIn is not { } design ? entry.Kind
            : connectors.GetValueOrDefault(AiCatalog.ConnectorKey(Text(design)) ?? "")?.Kind ?? connectors.GetValueOrDefault(Text("UiPathActivityTypeId") ?? "")?.Kind;

        bool IsHost(string name) => WorkflowScan.Member(activity, name, "Request URL") is { } url && scan.TraceBefore(activity, url.Model)
            // A text to compare with or the key of a lookup is no address. String.Format returns its texts, so they are dynamic.
            .SelectMany(value => value.Literals).Where(literal => literal.IsValue || literal.Dynamic)
            .Any(literal => AiCatalog.HostOf(hosts, literal.Text.Replace(SecretScanner.Hole, 'x')) is not null);
        string? Text(string name) => WorkflowScan.Member(activity, name)?.Model.DefinedExpression is { } text ? WorkflowScan.Unquote(text) : null;
    }

    // A model or an agent writes free text. A document step returns fields.
    internal static bool WritesText(WorkflowScan scan, IActivityModel activity) => Kind(scan, activity) is "genai" or "model" or "agent";

    private static JsonDocument Open(string name)
    {
        using var stream = typeof(AiSteps).Assembly.GetManifestResourceStream("Super.Governance.Activities.Data." + name)!;
        return JsonDocument.Parse(stream);
    }

    private static Dictionary<string, Entry> Read(JsonDocument document, string section, StringComparer comparer) =>
        document.RootElement.GetProperty(section).EnumerateObject().Where(item => !item.Value.TryGetProperty("agentIn", out _))
            .ToDictionary(item => item.Name, item => new Entry(Text(item.Value, "kind")!, Text(item.Value, "hostIn"), Text(item.Value, "connectorIn")), comparer);

    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() : null;
}
