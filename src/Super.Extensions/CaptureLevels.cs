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
    internal const string LimitKey = "Super.Extensions.CaptureLevelLimit";
    internal const string RequiredKey = "Super.Extensions.CaptureLevelRequired";
    internal static readonly CaptureLevels None = new(Inherit, Inherit);
    private static readonly CaptureLevels Blocked = new(Off, Off);

    /// <summary>The first of override, scope and rule that names a level, but never more than the limit.</summary>
    internal ActivityTelemetryLevel Select(ActivityTelemetryLevel rule, ActivityTelemetryLevel scope)
    {
        var level = Override != Inherit ? Override : scope != Inherit ? scope : rule;
        // Inherit at the end means the default, which permits everything.
        return Limit != Inherit && (level == Inherit || level > Limit) ? Limit : level;
    }

    internal static CaptureLevels Read(RunConfiguration run)
    {
        // Such a run delivers nothing.
        if (run.Disabled || run.Failed) return Blocked;
        try
        {
            var limit = run.ResolveMachine(LimitKey) is { } text ? ActivitySettings.ParseLevel(text.Trim()) : Inherit;
            bool required = run.ResolveMachine(RequiredKey) is { } flag && bool.Parse(flag);
            return new(required ? ActivitySettings.ParseLevel(run.Resolve(SuperExtensionsSettingKeys.CaptureLevel)?.GetValue().Trim())
                : ReadOptional(run), limit);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            run.Reject("The capture level that the machine configuration limits or requires is missing or invalid.");
            return Blocked;
        }
    }

    private static ActivityTelemetryLevel ReadOptional(RunConfiguration run)
    {
        try { return Parse(run.ResolveOptional(SuperExtensionsSettingKeys.CaptureLevel)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.WarnPolicy(run, run.Runtime, "Cannot read the capture level override. This run uses the project settings.");
        }
        try { return Parse(run.ProjectLiteral(SuperExtensionsSettingKeys.CaptureLevel)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return Inherit; }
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
