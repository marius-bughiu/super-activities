using System.Text.Json;
using System.Text.Json.Nodes;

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
                case "patterns" when PolicySetting.IsList(member.Value) && member.Value.GetArrayLength() is > 0 and <= RedactionDocument.MaxPatterns:
                    if (PolicySetting.Entries(member.Value).All(RedactionDocument.IsPattern)) continue;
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

    internal static PolicyResult Apply(JsonElement rule, string? current)
    {
        var (project, own) = (new RedactionDocument(), new JsonObject());
        if (!string.IsNullOrWhiteSpace(current))
        {
            // The reader rejects this text and then withholds everything. Leave that to it.
            try { project = RedactionDocument.Parse(current); }
            catch (FormatException) { return new(current, false); }
            own = JsonNode.Parse(current)!.AsObject();
        }
        bool overrides = false;
        foreach (var member in rule.EnumerateObject())
        {
            switch (member.Name)
            {
                case "mode":
                    // Masking and hashing keep the rest of the text. Dropping it is the strictest mode.
                    overrides |= own.ContainsKey("mode") && project.Mode != "drop";
                    own["mode"] = "drop";
                    break;
                case "allowListOnly":
                    overrides |= own.ContainsKey("allowListOnly") && !project.AllowListOnly;
                    own["allowListOnly"] = true;
                    break;
                case "patterns":
                    own["patterns"] = List(project.Patterns.Concat(PolicySetting.Entries(member.Value)));
                    break;
                default:
                    var listed = project.Properties;
                    // An allow-list without names permits nothing.
                    if (project.AllowListOnly && listed.Count == 0) break;
                    var allowed = PolicySetting.Entries(member.Value).ToArray();
                    var kept = listed.Count == 0 ? allowed : listed.Intersect(allowed, StringComparer.Ordinal).ToArray();
                    overrides |= kept.Length < listed.Count;
                    own["properties"] = List(kept);
                    // Alone, an empty list means no restriction, and here nothing may be left.
                    if (kept.Length == 0) own["allowListOnly"] = true;
                    break;
            }
        }
        return new(own.ToJsonString(), overrides);
    }

    private static JsonArray List(IEnumerable<string> entries) =>
        new(entries.Distinct(StringComparer.Ordinal).Select(static item => (JsonNode?)JsonValue.Create(item)).ToArray());
}
