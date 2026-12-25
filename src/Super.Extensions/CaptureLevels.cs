using Super.Shared;
using static Super.Extensions.ActivityTelemetryLevel;

namespace Super.Extensions;

// Implemented by the companion Diagnostics package. The level is fixed in the workflow definition,
// so it holds for exactly the activities below the scope. No branch, fault or reload can leak it.
internal interface ICaptureLevelScope
{
    ActivityTelemetryLevel Level { get; }
}

/// <summary>The run-time part of an activity's level: the override of this process and the administrator's limit.</summary>
internal sealed record CaptureLevels(ActivityTelemetryLevel Override, ActivityTelemetryLevel Limit)
{
    internal const string LimitKey = PolicySetting.LevelLimit;
    internal const string RequiredKey = "Super.Extensions.CaptureLevelRequired";
    internal static readonly CaptureLevels None = new(Inherit, Inherit);
    private static readonly CaptureLevels Blocked = new(Off, Off);

    /// <summary>The first of override, scope and rule that names a level, but never more than the limit or the cap.</summary>
    /// <param name="rule">Level of the project's rule for the activity.</param>
    /// <param name="scope">Level of the nearest enclosing Set Capture Level.</param>
    /// <param name="cap">Level that a rule of the operator's policy permits at most.</param>
    internal ActivityTelemetryLevel Select(ActivityTelemetryLevel rule, ActivityTelemetryLevel scope, ActivityTelemetryLevel cap = Inherit)
    {
        var level = Override != Inherit ? Override : scope != Inherit ? scope : rule;
        return Lower(Lower(level, Limit), cap);
    }

    // Inherit at the end means the default, which permits everything.
    private static ActivityTelemetryLevel Lower(ActivityTelemetryLevel level, ActivityTelemetryLevel limit) =>
        limit != Inherit && (level == Inherit || level > limit) ? limit : level;

    internal static CaptureLevels Read(RunConfiguration run)
    {
        // Such a run delivers nothing.
        if (run.Disabled || run.Failed) return Blocked;
        bool required = false;
        try
        {
            var limit = run.ResolveMachine(LimitKey) is { } text ? ActivitySettings.ParseLevel(text.Trim()) : Inherit;
            required = IsRequired(run);
            var level = required ? ActivitySettings.ParseLevel(run.Resolve(SuperExtensionsSettingKeys.CaptureLevel)?.GetValue().Trim())
                : ReadOptional(run);
            if (limit != Inherit && level > limit && run.Enforces(LimitKey)) run.ReportCapped(SuperExtensionsSettingKeys.CaptureLevel);
            return new(level, limit);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Load Configuration can supply a level. It cannot repair the machine file or lift a veto.
            bool vetoed = ex is ConfigurationFailure { Vetoed: true };
            run.Reject(vetoed ? ex.Message : "The capture level that the machine configuration limits or requires is missing or invalid.",
                lacksLevel: required && !vetoed);
            return Blocked;
        }
    }

    /// <summary>True if the machine file wants each process to have a readable override.</summary>
    internal static bool IsRequired(RunConfiguration run) => run.ResolveMachine(RequiredKey) is { } flag && bool.Parse(flag);

    /// <summary>False if a run with this override ignores it, or fails because the machine file wants a level.</summary>
    internal static bool Accepts(string? text, bool required)
    {
        try
        {
            if (required) ActivitySettings.ParseLevel(text?.Trim());
            else Parse(text);
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static ActivityTelemetryLevel ReadOptional(RunConfiguration run)
    {
        try { return Parse(run.ResolveOptional(SuperExtensionsSettingKeys.CaptureLevel)); }
        // A veto fails the configuration, as for any other setting.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && ex is not ConfigurationFailure { Vetoed: true })
        {
            var level = ReadDefault(run);
            if (run.Health.FirstLevelFailure(run.Runtime))
                RunHealth.WarnPolicy(run, run.Runtime, "Cannot read the capture level override. This run uses the configured default.");
            return level;
        }
    }

    private static ActivityTelemetryLevel ReadDefault(RunConfiguration run)
    {
        foreach (var value in run.LiteralDefaults(SuperExtensionsSettingKeys.CaptureLevel))
        {
            ActivityTelemetryLevel level;
            try { level = Parse(value.GetValue()); }
            catch (FormatException) { continue; }
            run.CheckPolicy(SuperExtensionsSettingKeys.CaptureLevel, value);
            return level;
        }
        return Inherit;
    }

    // A blank value cancels an override from a lower source.
    private static ActivityTelemetryLevel Parse(string? text) =>
        string.IsNullOrWhiteSpace(text) ? Inherit : ActivitySettings.ParseLevel(text.Trim());

    internal static string Validate(string? text)
    {
        if (text != null && RedactionSettings.IsAsset(text)) return string.Empty;
        try { Parse(text); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
    }
}
