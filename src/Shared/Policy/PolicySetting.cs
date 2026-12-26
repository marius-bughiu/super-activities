using System.Globalization;
using System.Text.Json;

namespace Super.Shared;

/// <summary>How a policy value and the value from other sources become one. Every kind can only tighten.</summary>
internal enum PolicyMerge
{
    /// <summary>The setting is on, whatever other sources say.</summary>
    OnlyTrue,
    /// <summary>The setting is off, whatever other sources say.</summary>
    OnlyFalse,
    /// <summary>The smaller number wins.</summary>
    Lowest,
    /// <summary>The larger number wins.</summary>
    Highest,
    /// <summary>The lower capture level wins.</summary>
    LowestLevel,
    /// <summary>The entries of both lists apply.</summary>
    Union,
    /// <summary>Only entries in both lists apply. Without another source, the list of the policy does.</summary>
    Intersection,
    /// <summary>Each member of the redaction policy has a rule of its own. See <see cref="PolicyRedaction"/>.</summary>
    Redaction,
    /// <summary>Only a server, a variable and a tool that both lists name are allowed. See <see cref="McpServerList"/>.</summary>
    McpServers,
    /// <summary>The lower limit of each budget wins. See <see cref="AiBudgets"/>.</summary>
    LowestBudget,
    /// <summary>The rules are a ceiling for each activity. Only the runtime can apply them.</summary>
    ActivityRules,
}

/// <summary>
/// What the reader of a setting does with a text that is no valid value. A policy must not turn on again what such a text turns off.
/// </summary>
internal enum InvalidValue
{
    /// <summary>It turns off a feature or stops the run. The policy leaves the text as it is.</summary>
    Refused,
    /// <summary>The same, but an empty text counts as no value.</summary>
    RefusedUnlessEmpty,
    /// <summary>It uses the default or turns off what the policy turns on. The policy replaces the text.</summary>
    Ignored,
}

/// <summary>The value to use, and whether the policy took something away from the other source.</summary>
internal readonly record struct PolicyResult(string? Text, bool Overrides);

/// <summary>One setting that a policy can contain. The key is the one that other sources use.</summary>
/// <param name="Key">Logical key. Its environment variable follows from it.</param>
/// <param name="Merge">Decides which JSON value the policy takes and how it applies.</param>
/// <param name="Default">What applies to a number when no source sets it. A policy must not loosen that either.</param>
/// <param name="Max">The largest number that the setting accepts.</param>
/// <param name="Types">Whether a list holds CLR type names, whose square brackets belong to them.</param>
/// <param name="Extension">The extension type that applies the setting. Without it the setting does nothing.</param>
/// <param name="Invalid">What an unreadable number or switch does.</param>
/// <param name="OperatorOnly">Whether the reader refuses a value that is not from the environment or the machine file.</param>
internal sealed record PolicySetting(string Key, PolicyMerge Merge, int Default = 0, int Max = 0, bool Types = false, string? Extension = null,
    InvalidValue Invalid = InvalidValue.Refused, bool OperatorOnly = false)
{
    internal const string LevelLimit = "Super.Extensions.CaptureLevelLimit";
    internal const string AllowedTypes = "Super.Extensions.AllowedExtensionTypes";
    internal const string RequiredTypes = "Super.Extensions.RequiredExtensionTypes";
    internal const string ForbiddenTypes = "Super.Extensions.ForbiddenExtensionTypes";
    internal const string Rules = "Super.Extensions.ActivityRules";
    internal const string BudgetLimit = "Super.Governance.AiBudgetLimit";
    private const string Trail = "Super.Audit.Trail.", Budgets = "Super.Governance.Activities.AiUsageExtension";
    private const InvalidValue Ignored = InvalidValue.Ignored, OrEmpty = InvalidValue.RefusedUnlessEmpty;

    /// <summary>
    /// Every setting that a policy can contain. For a new one, add a row here and in docs/super-policy.schema.json.
    /// Its consumer needs no change if it reads the setting through RunConfiguration.
    /// </summary>
    internal static readonly IReadOnlyList<PolicySetting> All =
    [
        new(LevelLimit, PolicyMerge.LowestLevel),
        new("Super.Extensions.CaptureLevelRequired", PolicyMerge.OnlyTrue),
        new("Super.Extensions.CaptureOutputArguments", PolicyMerge.OnlyFalse),
        new("Super.Extensions.AiPreviews", PolicyMerge.OnlyFalse),
        new("Super.Extensions.SensitiveNames", PolicyMerge.Union),
        new("Super.Extensions.SensitiveTypes", PolicyMerge.Union, Types: true),
        new("Super.Extensions.MaxValueLength", PolicyMerge.Lowest, Default: 1024, Max: 1_000_000, Invalid: Ignored),
        new("Super.Extensions.RedactionPolicy", PolicyMerge.Redaction),
        new(Rules, PolicyMerge.ActivityRules),
        new(AllowedTypes, PolicyMerge.Intersection, Types: true),
        new(RequiredTypes, PolicyMerge.Union, Types: true),
        new(ForbiddenTypes, PolicyMerge.Union, Types: true),
        new("Super.Extensions.FailJobOnAttachFailure", PolicyMerge.OnlyTrue, Invalid: Ignored),
        new("Super.Extensions.TestProfile", PolicyMerge.OnlyFalse),
        new("Super.AppInsights.Enabled", PolicyMerge.OnlyTrue, Extension: "Super.AppInsights.Activities.AppInsightsActivityExtension", Invalid: Ignored),
        new("Super.AppInsights.CaptureArguments", PolicyMerge.OnlyFalse),
        new("Super.AppInsights.CaptureExceptionMessages", PolicyMerge.OnlyFalse),
        new("Super.OpenTelemetry.Enabled", PolicyMerge.OnlyTrue, Extension: "Super.OpenTelemetry.Activities.OpenTelemetryExtension", Invalid: Ignored),
        new("Super.OpenTelemetry.AllowPlainHttp", PolicyMerge.OnlyFalse),
        new("Super.OpenTelemetry.CaptureArguments", PolicyMerge.OnlyFalse),
        new("Super.OpenTelemetry.CaptureExceptionMessages", PolicyMerge.OnlyFalse),
        new("Super.OpenTelemetry.Logs", PolicyMerge.OnlyFalse),
        new("Super.Siem.Enabled", PolicyMerge.OnlyTrue, Extension: "Super.Siem.Activities.SecurityEventForwarder", Invalid: Ignored),
        new("Super.Siem.CaptureInputs", PolicyMerge.OnlyFalse),
        new("Super.Siem.File.RetentionDays", PolicyMerge.Highest, Default: 7, Max: 3650),
        new(Trail + "Enabled", PolicyMerge.OnlyTrue, Extension: "Super.Audit.Activities.AuditTrailExtension", Invalid: Ignored),
        new(Trail + "CaptureInputs", PolicyMerge.OnlyFalse),
        new(Trail + "CheckpointRecords", PolicyMerge.Lowest, Default: 200, Max: 10_000, Invalid: OrEmpty),
        new(Trail + "CheckpointSeconds", PolicyMerge.Lowest, Default: 60, Max: 3600, Invalid: OrEmpty),
        new(Trail + "LocalRetentionDays", PolicyMerge.Highest, Default: 30, Max: 3650, Invalid: OrEmpty),
        new(Trail + "Aws.RetentionDays", PolicyMerge.Highest, Default: 1, Max: 36_500, Invalid: OrEmpty),
        new(BudgetLimit, PolicyMerge.LowestBudget, Extension: Budgets),
        new("Super.Mcp.AllowedServers", PolicyMerge.McpServers),
        new("Super.Diagnostics.RunSummary.Enabled", PolicyMerge.OnlyTrue, Extension: "Super.Diagnostics.Activities.RunSummaryExtension", Invalid: Ignored),
        new("Super.Diagnostics.RunSummary.IncludeMessages", PolicyMerge.OnlyFalse),
        new("Super.Diagnostics.FlightRecorder.CaptureArguments", PolicyMerge.OnlyFalse),
        new("Super.Diagnostics.FlightRecorder.RetentionDays", PolicyMerge.Lowest, Default: 7, Max: 3650),
        new("Super.Diagnostics.FailureSnapshot.IncludeMessages", PolicyMerge.OnlyFalse, OperatorOnly: true),
        new("Super.Diagnostics.FailureSnapshot.IncludeStack", PolicyMerge.OnlyFalse, OperatorOnly: true),
        new("Super.Diagnostics.FailureSnapshot.RetentionDays", PolicyMerge.Lowest, Default: 7, Max: 3650, OperatorOnly: true),
    ];

    private static readonly Dictionary<string, PolicySetting> ByKey = All.ToDictionary(static item => item.Key, StringComparer.Ordinal);

    /// <summary>From nothing to everything.</summary>
    internal static readonly IReadOnlyList<string> Levels = ["Off", "Summary", "Errors", "Span", "Span+Arguments"];

    internal static PolicySetting? Find(string key) => ByKey.GetValueOrDefault(key);

    /// <summary>The policy alone decides, so nobody needs to know the value of another source.</summary>
    internal bool Decides => !OperatorOnly && (Merge is PolicyMerge.OnlyTrue or PolicyMerge.OnlyFalse);

    /// <summary>What is wrong with the value in a policy, or null.</summary>
    internal string? Check(JsonElement value) => Merge switch
    {
        // The other value would do nothing, and its author would expect something.
        PolicyMerge.OnlyTrue => value.ValueKind == JsonValueKind.True ? null : "A policy can only set this to true.",
        PolicyMerge.OnlyFalse => value.ValueKind == JsonValueKind.False ? null : "A policy can only set this to false.",
        PolicyMerge.Lowest or PolicyMerge.Highest => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) &&
            number >= 1 && number <= Max ? null : $"Use a whole number from 1 to {Max}.",
        PolicyMerge.LowestLevel => Level(value) >= 0 ? null : $"Use one of {string.Join(", ", Levels)}.",
        PolicyMerge.Union or PolicyMerge.Intersection => IsList(value) ? null : "Use an array of different, nonempty texts.",
        PolicyMerge.Redaction => PolicyRedaction.Check(value),
        PolicyMerge.McpServers => McpServerList.IsValid(value) ? null
            : "Use {\"servers\": [...]}. Each entry needs \"url\" or \"command\" with \"arguments\" and \"variables\", and \"tools\" with a list of names.",
        PolicyMerge.LowestBudget => AiBudgets.IsValid(value) ? null : "Use an object with \"job\" or \"process\" and at least one limit.",
        _ => PolicyActivityRule.Check(value),
    };

    /// <param name="rule">A value that passed <see cref="Check"/>.</param>
    /// <param name="current">The value that applies without a policy, or null.</param>
    internal PolicyResult Apply(JsonElement rule, string? current)
    {
        switch (Merge)
        {
            case PolicyMerge.OnlyTrue or PolicyMerge.OnlyFalse:
                bool wanted = Merge == PolicyMerge.OnlyTrue;
                bool set = bool.TryParse(current, out bool flag);
                if (set ? flag == wanted : current != null && Invalid != InvalidValue.Ignored) return new(current, false);
                return new(wanted ? "true" : "false", current != null);
            case PolicyMerge.Lowest or PolicyMerge.Highest:
                // Read the number exactly as its reader does.
                bool ignored = Invalid == InvalidValue.Ignored;
                bool valid = int.TryParse(current, ignored ? NumberStyles.Integer : NumberStyles.None, CultureInfo.InvariantCulture, out int own) &&
                    own > 0 && (ignored || own <= Max);
                bool unset = current == null || Invalid == InvalidValue.RefusedUnlessEmpty && string.IsNullOrWhiteSpace(current);
                if (!valid && !unset && !ignored) return new(current, false);
                if (!valid) own = Default;
                int limit = rule.GetInt32();
                int result = Merge == PolicyMerge.Lowest ? Math.Min(own, limit) : Math.Max(own, limit);
                return valid && result == own ? new(current, false) : new(result.ToString(CultureInfo.InvariantCulture), !unset);
            case PolicyMerge.LowestLevel:
                if (current == null || current.Trim() == "Inherit") return new(rule.GetString(), false);
                int chosen = LevelIndex(current.Trim());
                // The reader rejects a limit that it does not know, also an empty one. The policy must not repair it with a weaker one.
                return chosen <= Level(rule) ? new(current, false) : new(rule.GetString(), true);
            case PolicyMerge.Union:
                return new(Write(Split(current).Concat(Entries(rule))), false);
            case PolicyMerge.Intersection:
                if (string.IsNullOrWhiteSpace(current)) return new(rule.GetRawText(), false);
                var listed = Split(current);
                var kept = listed.Intersect(Entries(rule), StringComparer.Ordinal).ToArray();
                return kept.Length == listed.Distinct(StringComparer.Ordinal).Count() ? new(current, false) : new(Write(kept), true);
            case PolicyMerge.Redaction: return PolicyRedaction.Apply(rule, current);
            case PolicyMerge.McpServers: return McpServerList.Narrow(rule, current);
            case PolicyMerge.LowestBudget: return AiBudgets.Lower(rule, current);
            default: return new(current, false);
        }
    }

    internal static int LevelIndex(string? level)
    {
        for (int i = 0; i < Levels.Count; i++)
            if (Levels[i] == level) return i;
        return -1;
    }

    private static int Level(JsonElement value) => value.ValueKind == JsonValueKind.String ? LevelIndex(value.GetString()) : -1;

    private IReadOnlyList<string> Split(string? text) =>
        string.IsNullOrWhiteSpace(text) ? Array.Empty<string>() : SettingList.Split(text, Types);

    internal static IEnumerable<string> Entries(JsonElement list) => list.EnumerateArray().Select(static item => item.GetString()!);

    internal static string Write(IEnumerable<string> entries) => JsonSerializer.Serialize(entries.Distinct(StringComparer.Ordinal));

    internal static bool IsList(JsonElement value) => value.ValueKind == JsonValueKind.Array &&
        value.EnumerateArray().All(static item => item.ValueKind == JsonValueKind.String &&
            item.GetString() is { Length: <= 512 } text && !string.IsNullOrWhiteSpace(text) && text.Trim() == text && !text.Any(char.IsControl)) &&
        Entries(value).Distinct(StringComparer.Ordinal).Count() == value.GetArrayLength();
}
