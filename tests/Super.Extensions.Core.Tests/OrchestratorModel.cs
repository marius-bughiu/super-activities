using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Super.Extensions.Core.Tests;

/// <summary>
/// A model of the audit, job and asset lists of Orchestrator, written from the UiPath documentation. Like the real server it
/// pages by position, refuses more than 100 records and returns only the selected fields. A test can change the lists
/// between two requests. A real server can differ.
/// </summary>
internal sealed class OrchestratorModel
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _times = [];
    private int _nextId = 1000;

    internal List<JsonObject> TenantAudits { get; } = [];
    internal List<JsonObject> Jobs { get; } = [];
    internal List<JsonObject> OrganizationAudits { get; } = [];
    internal List<JsonObject> UnifiedAudits { get; } = [];
    internal List<JsonObject> Assets { get; } = [];
    /// <summary>Method, path with query and body of each request.</summary>
    internal List<(string Method, string Url, string Body)> Requests { get; } = [];
    internal DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-01T12:00:00Z", CultureInfo.InvariantCulture);
    /// <summary>Called with the address before each answer. A result replaces the answer.</summary>
    internal Func<string, (int Status, string Json)?>? Before { get; set; }
    /// <summary>Called with the address after each answer was made.</summary>
    internal Action<string>? After { get; set; }

    internal static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    internal JsonObject AddAudit(DateTimeOffset time, int? id = null)
    {
        var number = id ?? _nextId++;
        var item = new JsonObject
        {
            ["Id"] = number, ["ExecutionTime"] = Time(time), ["Component"] = "Assets", ["Action"] = "Update",
            ["OperationText"] = $"User admin updated asset {number}", ["DisplayName"] = "Limits", ["EntityId"] = 7,
            ["UserName"] = "admin", ["UserId"] = 3, ["UserType"] = "User", ["Parameters"] = "parameters-marker"
        };
        TenantAudits.Add(item);
        return item;
    }

    internal JsonObject AddJob(DateTimeOffset created, DateTimeOffset? started = null, DateTimeOffset? ended = null, string state = "Pending", int? id = null)
    {
        var item = new JsonObject
        {
            ["Id"] = id ?? _nextId++, ["Key"] = Guid.NewGuid().ToString(), ["State"] = state, ["CreationTime"] = Time(created),
            ["StartTime"] = started is { } start ? Time(start) : null, ["EndTime"] = ended is { } end ? Time(end) : null,
            ["ReleaseName"] = "Invoices_Production", ["SourceType"] = "Schedule", ["HostMachineName"] = "RPA-01",
            ["OrganizationUnitFullyQualifiedName"] = "Finance", ["Info"] = "info-marker",
            ["InputArguments"] = """{"Password":"input-marker"}""", ["OutputArguments"] = """{"Result":"output-marker"}"""
        };
        Jobs.Add(item);
        return item;
    }

    internal JsonObject AddOrganizationAudit(DateTimeOffset time, string message)
    {
        var item = new JsonObject
        {
            ["createdOn"] = Time(time).Replace("Z", "+00:00"), ["category"] = "User", ["action"] = "Login",
            ["auditLogDetails"] = """{"userName":"Ada","email":"ada@example.com"}""", ["userName"] = "Ada", ["email"] = "ada@example.com",
            ["message"] = message, ["detailsVersion"] = "1.0", ["source"] = "Cis"
        };
        OrganizationAudits.Add(item);
        return item;
    }

    internal JsonObject AddUnifiedAudit(DateTimeOffset time, string? id = null)
    {
        var item = new JsonObject
        {
            ["id"] = id ?? Guid.NewGuid().ToString(), ["createdOn"] = Time(time), ["organizationId"] = Guid.NewGuid().ToString(),
            ["organizationName"] = "acme", ["tenantId"] = null, ["tenantName"] = "ops", ["actorId"] = "17", ["actorName"] = "Ada",
            ["actorEmail"] = "ada@example.com", ["eventType"] = "Update", ["eventSource"] = "Identity", ["eventTarget"] = "Group",
            ["eventDetails"] = "{}", ["eventSummary"] = "Ada changed a group", ["status"] = 0,
            ["clientInfo"] = new JsonObject { ["ipAddress"] = "192.0.2.10", ["ipCountry"] = "RO" }
        };
        UnifiedAudits.Add(item);
        return item;
    }

    internal JsonObject AddAsset(string name, string value)
    {
        var item = new JsonObject
        {
            ["Id"] = _nextId++, ["Name"] = name, ["ValueType"] = "Text", ["ValueScope"] = "Global", ["StringValue"] = value,
            ["Description"] = "Kept", ["Tags"] = new JsonArray()
        };
        Assets.Add(item);
        return item;
    }

    internal (int Status, string Json) Answer(string method, string url, string body)
    {
        lock (_gate)
        {
            Requests.Add((method, url, body));
            if (Before?.Invoke(url) is { } other) return other;
            var answer = Route(method, url, body);
            After?.Invoke(url);
            return answer;
        }
    }

    private (int, string) Route(string method, string url, string body)
    {
        var (path, query) = (url.Split('?')[0], Query(url));
        if (path.EndsWith("/connect/token")) return (200, """{"access_token":"external","expires_in":3600,"token_type":"Bearer"}""");
        if (Regex.Match(path, @"/odata/Assets\((\d+)\)$") is { Success: true } change && method == "PUT")
        {
            var index = Assets.FindIndex(asset => (int)asset["Id"]! == int.Parse(change.Groups[1].Value));
            Assets[index] = JsonNode.Parse(body)!.AsObject();
            return (200, "");
        }
        if (method != "GET") return (405, "{}");
        if (path.EndsWith("/odata/Assets"))
            return Entities([.. Assets.Where(asset => query["$filter"] == $"Name eq '{asset["Name"]}'")], query);
        if (path.EndsWith("/odata/AuditLogs")) return Entities(TenantAudits, query);
        if (path.EndsWith("/odata/Jobs")) return Entities(Jobs, query);
        if (path.Contains("/orgaudit_/api/query/events")) return Unified(query);
        if (path.Contains("/audit_/api/auditlogs")) return Classic(query);
        return (404, "{}");
    }

    private (int, string) Entities(IEnumerable<JsonObject> items, Dictionary<string, string> query)
    {
        var top = int.Parse(query["$top"]);
        if (top > 100) return (400, "{}");
        if (query.TryGetValue("$filter", out var filter) && !filter.StartsWith("Name"))
        {
            var ranges = Regex.Matches(filter, @"\((\w+) ge (\S+) and \w+ lt (\S+?)\)").Select(range => range.Groups)
                .Select(range => (Name: range[1].Value, From: Parse(range[2].Value), To: Parse(range[3].Value))).ToArray();
            items = items.Where(item => ranges.Any(range => (string?)item[range.Name] is { } text &&
                Parse(text) >= range.From && Parse(text) < range.To));
        }
        var all = items.OrderBy(item => (int)item["Id"]!).ToArray();
        var fields = query.GetValueOrDefault("$select")?.Split(',');
        var page = all.Skip(int.Parse(query.GetValueOrDefault("$skip", "0"))).Take(top).Select(item => fields == null
            ? item.DeepClone() : new JsonObject(fields.Select(name => new KeyValuePair<string, JsonNode?>(name, item[name]?.DeepClone()))));
        return (200, new JsonObject { ["@odata.count"] = all.Length, ["value"] = new JsonArray([.. page]) }.ToJsonString());
    }

    private (int, string) Classic(Dictionary<string, string> query)
    {
        var all = OrganizationAudits.AsEnumerable().Reverse().OrderByDescending(item => Parse((string)item["createdOn"]!)).ToArray();
        var page = all.Skip(int.Parse(query.GetValueOrDefault("skip", "0"))).Take(int.Parse(query["top"])).Select(item => item.DeepClone());
        return (200, new JsonObject { ["totalCount"] = all.Length, ["results"] = new JsonArray([.. page]) }.ToJsonString());
    }

    private (int, string) Unified(Dictionary<string, string> query)
    {
        var time = (JsonObject item) => Parse((string)item["createdOn"]!);
        var all = UnifiedAudits.Where(item => !query.ContainsKey("from") || time(item) >= Parse(query["from"]) && time(item) <= Parse(query["to"]))
            .OrderByDescending(time).ThenByDescending(item => (string)item["id"]!, StringComparer.Ordinal).ToArray();
        if (query.TryGetValue("before", out var before))
            all = [.. all.Where(item => time(item) < Parse(before) ||
                time(item) == Parse(before) && string.CompareOrdinal((string)item["id"]!, query["beforeId"]) < 0)];
        var page = all.Take(Math.Min(200, int.Parse(query["maxCount"]))).ToArray();
        var last = page.LastOrDefault();
        // The host is not Orchestrator. A client that follows this address sends its token elsewhere.
        var previous = last == null || page.Length == all.Length ? null
            : $"https://elsewhere.example/api/query/events?before={WebUtility.UrlEncode((string)last["createdOn"]!)}&beforeId={last["id"]}";
        return (200, new JsonObject { ["auditEvents"] = new JsonArray([.. page.Select(item => item.DeepClone())]), ["next"] = null, ["previous"] = previous }.ToJsonString());
    }

    // The same times are compared for every page.
    private DateTimeOffset Parse(string text)
    {
        if (!_times.TryGetValue(text, out var time)) _times[text] = time = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
        return time;
    }

    private static Dictionary<string, string> Query(string url) => url.Contains('?')
        ? url[(url.IndexOf('?') + 1)..].Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1])) : [];
}
