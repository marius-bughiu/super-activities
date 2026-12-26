using System.Text.Json;

namespace Super.Shared;

/// <summary>
/// Rules that cap what an activity may send. They have the form of the project's activity rules, without the
/// fields that ask for more, such as a milestone. As there, the first rule that matches an activity counts.
/// </summary>
internal static class PolicyActivityRule
{
    internal static string? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0) return "Use an array of rules.";
        int number = 0;
        foreach (var rule in value.EnumerateArray())
        {
            number++;
            if (CheckRule(rule) is { } problem) return $"Rule {number}. {problem}";
        }
        return null;
    }

    private static string? CheckRule(JsonElement rule)
    {
        if (rule.ValueKind != JsonValueKind.Object) return "Use an object.";
        bool selects = false, limits = false, arguments = false;
        string level = "Inherit";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in rule.EnumerateObject())
        {
            if (!names.Add(member.Name)) return "Name each field once.";
            switch (member.Name)
            {
                case "type" or "displayName" or "idRef":
                    if (member.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(member.Value.GetString()))
                        return "Use a nonempty text for type, displayName and idRef.";
                    selects = true;
                    break;
                case "level":
                    level = member.Value.ValueKind == JsonValueKind.String ? member.Value.GetString()! : "";
                    if (PolicySetting.LevelIndex(level) < 0) return $"Use one of {string.Join(", ", PolicySetting.Levels)} for level.";
                    limits = true;
                    break;
                case "arguments":
                    if (!PolicySetting.IsList(member.Value)) return "Use a list of argument names for arguments.";
                    arguments = member.Value.GetArrayLength() > 0;
                    limits = true;
                    break;
                default: return "Use only type, displayName, idRef, level and arguments.";
            }
        }
        if (!selects) return "Name a type, displayName or idRef.";
        if (!limits) return "Set level or arguments.";
        if (level == "Span+Arguments" && !arguments) return "List the arguments to allow for Span+Arguments.";
        return arguments && level is not ("Inherit" or "Span+Arguments") ? "Only Span+Arguments permits argument values." : null;
    }
}
