using System.Activities;
using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Text.Json;
using Super.Shared;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>One snapshot per dispatcher policy. Never store settings on a shared workflow definition.</summary>
internal sealed class ActivityRules
{
    private sealed record Rule(string? Type, string? DisplayName, string? IdRef, ActivitySettings Settings);

    internal static readonly ActivityRules Empty = new([], ActivitySettings.Default);
    private static readonly ActivitySettings Unmatched = new(arguments: []);
    private static readonly ActivityRules Invalid = new([], new ActivitySettings(ActivityTelemetryLevel.Off));
    private readonly Rule[] _rules;
    private readonly ActivitySettings _fallback;
    private readonly ConcurrentDictionary<Activity, ActivitySettings>? _matches;
    private readonly CaptureLevels _levels;
    // The rules of the operator's policy, and what to do when they lower a rule of the project.
    private readonly (ActivityRules Rules, Action Lowered)? _ceiling;

    private ActivityRules(Rule[] rules, ActivitySettings fallback, CaptureLevels? levels = null,
        (ActivityRules, Action)? ceiling = null)
    {
        _ceiling = ceiling;
        _levels = levels ?? CaptureLevels.None;
        _rules = rules;
        _fallback = fallback;
        if (rules.Length > 0 || ceiling != null) _matches = new(ReferenceEqualityComparer.Instance);
    }

    internal ActivityRules With(VolumePolicy volume, CaptureLevels levels)
    {
        // Unreadable rules hide everything. No override or scope may show it again.
        if (volume.Invalid || ReferenceEquals(this, Invalid)) return Invalid;
        if (volume.DefaultLevel == ActivityTelemetryLevel.Inherit && levels == CaptureLevels.None) return this;
        return new(_rules.Select(rule => rule with
        {
            Settings = rule.Settings.WithDefault(volume.DefaultLevel)
        }).ToArray(), _fallback.WithDefault(volume.DefaultLevel), levels);
    }

    /// <summary>The same rules below those of the operator's policy.</summary>
    internal ActivityRules Under(RunConfiguration? run)
    {
        if (run?.Central.Rules is not { } policy || ReferenceEquals(this, Invalid)) return this;
        void Lowered() => run.ReportCapped(SuperExtensionsSettingKeys.ActivityRules);
        if (run.Enforces(CaptureLevels.LimitKey) && _rules.Any(rule => rule.Settings.Level > _levels.Limit)) Lowered();
        return policy.Find(PolicySetting.Rules) is { } rules
            ? new(_rules, _fallback, _levels, (Parse(rules.GetRawText()), Lowered)) : this;
    }

    /// <summary>Whether a rule names the security event of an activity.</summary>
    internal bool SelectSecurityEvents => Array.Exists(_rules, static rule => rule.Settings.SecurityEvent != null);

    internal void Forget(Activity activity) => _matches?.TryRemove(activity, out _);

    /// <param name="activity">Definition that the rules select.</param>
    /// <param name="scope">Level of the nearest enclosing Set Capture Level.</param>
    internal ActivitySettings For(Activity activity, ActivityTelemetryLevel scope = ActivityTelemetryLevel.Inherit)
    {
        var settings = _matches?.GetOrAdd(activity, static (item, rules) => rules.Match(item), this) ?? _fallback;
        return ReferenceEquals(this, Invalid) ? settings : settings.At(_levels.Select(settings.Level, scope, settings.Cap));
    }

    private ActivitySettings Match(Activity activity)
    {
        var own = Find(activity);
        // An activity that no rule of the policy names keeps the project's settings.
        if (_ceiling is not var (policy, lowered) || policy.Find(activity) is var ceiling && ReferenceEquals(ceiling, Unmatched)) return own;
        if (own.Exceeds(ceiling)) lowered();
        return own.Under(ceiling);
    }

    private ActivitySettings Find(Activity activity)
    {
        string? idRef = null;
        foreach (var rule in _rules)
        {
            if (rule.Type != null && rule.Type != activity.GetType().FullName &&
                rule.Type != SecurityActivityMap.TypeName(activity.GetType())) continue;
            if (rule.DisplayName != null &&
                !FileSystemName.MatchesSimpleExpression(rule.DisplayName, activity.DisplayName, ignoreCase: false)) continue;
            if (rule.IdRef != null)
            {
                idRef ??= ActivityIdentity.IdRef(activity) ?? string.Empty;
                if (rule.IdRef != idRef) continue;
            }
            return rule.Settings;
        }
        return _fallback;
    }

    internal static ActivityRules Read(IActivitiesSettingsReader? reader, IExecutorRuntime? runtime)
    {
        try
        {
            if (reader == null || !reader.TryGetValue(SuperExtensionsSettingKeys.ActivityRules, out string json))
                return Empty;
            return Parse(json);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Never disclose user-supplied JSON or exception text in a Robot log.
            RunHealth.WarnPolicy(reader, runtime, "Cannot read Activity rules. Automatic activity telemetry and argument " +
                "delivery are off for this run. Check the rules in Super Extensions project settings.");
            return Invalid;
        }
    }

    internal static string Validate(string? json)
    {
        try { Parse(json); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return "Enter a JSON array of activity rules."; }
    }

    internal static ActivityRules Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new FormatException("Enter a JSON array of activity rules.");
        if (doc.RootElement.GetArrayLength() == 0) return Empty;

        var rules = new List<Rule>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            try { rules.Add(ParseRule(item)); }
            catch (FormatException ex) { throw new FormatException($"Rule {rules.Count + 1}. {ex.Message}"); }
        }
        return new ActivityRules(rules.ToArray(), Unmatched);
    }

    private static Rule ParseRule(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException("Each rule must be an object.");
        string? type = null, display = null, id = null, milestone = null, securityEvent = null;
        bool screenshot = false;
        var level = ActivityTelemetryLevel.Inherit;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in item.EnumerateObject())
        {
            if (!fields.Add(field.Name)) throw new FormatException("Specify each field only once.");
            var value = field.Value;
            switch (field.Name)
            {
                case "type": type = Text(value); break;
                case "displayName": display = Text(value); break;
                case "idRef": id = Text(value); break;
                case "milestone": milestone = Text(value); break;
                case "securityEvent": securityEvent = SecurityActivityMap.Kind(Text(value)); break;
                case "screenshot":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new FormatException("Use true or false for screenshot.");
                    screenshot = value.GetBoolean();
                    break;
                case "arguments":
                    if (value.ValueKind != JsonValueKind.Array)
                        throw new FormatException("Use an array of exact argument names.");
                    foreach (var name in value.EnumerateArray()) names.Add(Text(name));
                    break;
                case "level":
                    level = ActivitySettings.ParseLevel(Text(value));
                    break;
                default: throw new FormatException("Unknown field. Check the spelling and case of each name.");
            }
        }
        if (type == null && display == null && id == null)
            throw new FormatException("Specify type, displayName or idRef.");
        if (!fields.Overlaps(["level", "milestone", "arguments", "screenshot", "securityEvent"]))
            throw new FormatException("Specify at least one setting.");
        if (level == ActivityTelemetryLevel.SpanWithArguments && names.Count == 0)
            throw new FormatException("List the arguments to allow for Span+Arguments.");
        if (names.Count > 0 && level is not (ActivityTelemetryLevel.Inherit or ActivityTelemetryLevel.SpanWithArguments))
            throw new FormatException("Only Inherit and Span+Arguments permit argument values.");

        return new Rule(type, display, id, new ActivitySettings(level, names, milestone, screenshot, securityEvent));
    }

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()! : throw new FormatException("Use a nonempty string for each name or value.");
}
