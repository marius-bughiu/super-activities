using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>
/// The part of the redaction policy that a central policy can demand. The project keeps its id and its HMAC key,
/// because existing tokens depend on them.
/// </summary>
internal static class PolicyRedaction
{
    internal static string? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return "Use an object with mode, allowListOnly, patterns or properties.";
        foreach (var member in value.EnumerateObject())
        {
            switch (member.Name)
            {
                case "mode" when member.Value.ValueKind == JsonValueKind.String && member.Value.GetString() == "drop":
                case "allowListOnly" when member.Value.ValueKind == JsonValueKind.True:
                case "properties" when PolicySetting.IsList(member.Value) && member.Value.GetArrayLength() > 0:
                    continue;
                case "patterns" when PolicySetting.IsList(member.Value) && member.Value.GetArrayLength() is > 0 and <= 8:
                    if (PolicySetting.Entries(member.Value).All(IsPattern)) continue;
                    return "One of the patterns is no valid .NET regular expression.";
                case "mode": return "A policy can only set mode to drop.";
                case "allowListOnly": return "A policy can only set allowListOnly to true.";
                case "properties": return "Use a list of property names for properties.";
                case "patterns": return "Use a list of one to eight regular expressions for patterns.";
                default: return "Use only mode, allowListOnly, patterns and properties.";
            }
        }
        return value.EnumerateObject().Any() ? null : "Set at least one member.";
    }

    private static bool IsPattern(string pattern)
    {
        try { _ = new Regex(pattern, RegexOptions.CultureInvariant); return true; }
        catch (ArgumentException) { return false; }
    }

    internal static PolicyResult Apply(JsonElement rule, string? current)
    {
        JsonObject own;
        try
        {
            own = string.IsNullOrWhiteSpace(current) ? new() : JsonNode.Parse(current) as JsonObject ?? throw new JsonException();
            bool overrides = false;
            // An allow-list without names permits nothing. The policy can set the member below, so read it first.
            bool permitsNothing = own["allowListOnly"]?.GetValue<bool>() == true && Texts(own["properties"]).Length == 0;
            foreach (var member in rule.EnumerateObject())
            {
                switch (member.Name)
                {
                    case "mode":
                        // Masking and hashing keep the rest of the text. Dropping it is the strictest mode.
                        overrides |= own["mode"] is { } mode && mode.GetValue<string>() != "drop";
                        own["mode"] = "drop";
                        break;
                    case "allowListOnly":
                        overrides |= own["allowListOnly"]?.GetValue<bool>() == false;
                        own["allowListOnly"] = true;
                        break;
                    case "patterns":
                        own["patterns"] = List(Texts(own["patterns"]).Concat(PolicySetting.Entries(member.Value)));
                        break;
                    default:
                        if (permitsNothing) break;
                        var listed = Texts(own["properties"]);
                        var allowed = PolicySetting.Entries(member.Value).ToArray();
                        var kept = listed.Length == 0 ? allowed : listed.Intersect(allowed, StringComparer.Ordinal).ToArray();
                        overrides |= listed.Length > 0 && kept.Length < listed.Length;
                        own["properties"] = List(kept);
                        // Alone, an empty list means no restriction, and here nothing may be left.
                        if (kept.Length == 0) own["allowListOnly"] = true;
                        break;
                }
            }
            return new(own.ToJsonString(), overrides);
        }
        // The reader rejects this text and then withholds everything. Leave that to it.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return new(current, false);
        }
    }

    private static string[] Texts(JsonNode? list) => list == null ? [] : list.AsArray().Select(static item => item!.GetValue<string>()).ToArray();

    private static JsonArray List(IEnumerable<string> entries) =>
        new(entries.Distinct(StringComparer.Ordinal).Select(static item => (JsonNode?)JsonValue.Create(item)).ToArray());
}
