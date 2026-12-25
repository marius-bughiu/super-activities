using System.IO.Enumeration;
using System.Text.Json;
using Super.Shared;

namespace Super.Cli.Policies;

/// <summary>
/// Compares the activity rules of a project with those of a policy without the workflows. A run compares them for each
/// activity, so two rules that only overlap give no certain answer here.
/// </summary>
internal static class ActivityRuleCheck
{
    private enum Overlap { None, Some, All }
    private sealed record Rule(string? Type, string? DisplayName, string? IdRef, int Level, string[] Arguments);

    /// <param name="ceiling">The rules of the policy, if any.</param>
    /// <param name="project">The rules of the project.</param>
    /// <param name="limit">The highest level that the policy permits, or null.</param>
    /// <param name="defaultLevel">The level of project rules that name none.</param>
    /// <returns>The numbers of the rules that the policy lowers, and of those that it can lower.</returns>
    internal static (List<int> Lowered, List<int> Possible) Compare(JsonElement? ceiling, string project, string? limit, string? defaultLevel)
    {
        var caps = ceiling is { } rules ? Read(rules, null) : [];
        using var document = JsonDocument.Parse(project);
        List<int> lowered = [], possible = [];
        int number = 0;
        foreach (var own in Read(document.RootElement, defaultLevel))
        {
            number++;
            var result = limit != null && own.Level > PolicySetting.LevelIndex(limit) ? Overlap.All : Compare(own, caps);
            if (result != Overlap.None) (result == Overlap.All ? lowered : possible).Add(number);
        }
        return (lowered, possible);
    }

    private static Overlap Compare(Rule own, List<Rule> caps)
    {
        var result = Overlap.None;
        // An earlier rule can already decide for some of the activities and lower nothing there.
        bool shielded = false;
        foreach (var cap in caps)
        {
            var overlap = Matches(own, cap);
            bool exceeds = cap.Level >= 0 && own.Level > cap.Level || own.Arguments.Except(cap.Arguments, StringComparer.Ordinal).Any();
            if (overlap != Overlap.None && exceeds) result = shielded ? Overlap.Some : overlap;
            shielded |= overlap == Overlap.Some && !exceeds;
            // The first rule that matches an activity counts, so no later one can reach what this one covers.
            if (overlap == Overlap.All) return result;
        }
        return result;
    }

    // Which part of the activities of the project's rule the policy's rule also selects.
    private static Overlap Matches(Rule own, Rule cap)
    {
        Overlap[] parts =
        [
            Part(own.Type, cap.Type, static (own, cap) => Definition(own) == Definition(cap) ? Overlap.Some : Overlap.None),
            Part(own.IdRef, cap.IdRef, static (_, _) => Overlap.None),
            // The name * is every activity, also those of a rule without a name.
            Part(own.DisplayName, cap.DisplayName == "*" ? null : cap.DisplayName, static (own, cap) =>
                !IsPattern(own) ? FileSystemName.MatchesSimpleExpression(cap, own, ignoreCase: false) ? Overlap.All : Overlap.None
                : IsPattern(cap) || FileSystemName.MatchesSimpleExpression(own, cap, ignoreCase: false) ? Overlap.Some : Overlap.None)
        ];
        return parts.Min();
    }

    private static Overlap Part(string? own, string? cap, Func<string, string, Overlap> compare) =>
        cap == null || own == cap ? Overlap.All : own == null ? Overlap.Some : compare(own, cap);

    // A rule can name a generic type with or without its arguments.
    private static string Definition(string type) => type.Split('[')[0];

    private static bool IsPattern(string name) => name.AsSpan().IndexOfAny('*', '?', '\\') >= 0;

    private static List<Rule> Read(JsonElement rules, string? defaultLevel)
    {
        var result = new List<Rule>();
        foreach (var rule in rules.EnumerateArray())
        {
            string? Text(string name) => rule.TryGetProperty(name, out var value) ? value.GetString() : null;
            string level = Text("level") ?? "Inherit";
            if (level == "Inherit") level = defaultLevel ?? level;
            else if (PolicySetting.LevelIndex(level) < 0) throw new JsonException();
            result.Add(new(Text("type"), Text("displayName"), Text("idRef"), PolicySetting.LevelIndex(level),
                rule.TryGetProperty("arguments", out var names) ? [.. names.EnumerateArray().Select(static name => name.GetString()!)] : []));
        }
        return result;
    }
}
