using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>Requested telemetry detail for an activity. No level enables capture by itself.</summary>
public enum ActivityTelemetryLevel
{
    /// <summary>Use the normal run policy for activity events and arguments.</summary>
    Inherit,
    /// <summary>Skip automatic telemetry for this activity.</summary>
    Off,
    /// <summary>Omit individual events while allowing aggregate reporting.</summary>
    Summary,
    /// <summary>Emit an individual event only for a faulted activity.</summary>
    Errors,
    /// <summary>Emit an individual event without arguments.</summary>
    Span,
    /// <summary>Permit filtered arguments if capture is also enabled for the run.</summary>
    SpanWithArguments,
}

/// <summary>
/// Settings selected for an activity definition in this run. An extension receives callbacks even
/// when telemetry is off so it can still finish the run and release resources.
/// </summary>
public sealed class ActivitySettings
{
    internal static readonly ActivitySettings Default = new();
    private readonly HashSet<string>? _arguments;

    internal ActivitySettings(ActivityTelemetryLevel level = ActivityTelemetryLevel.Inherit,
        HashSet<string>? arguments = null, string? milestone = null, bool screenshot = false, string? securityEvent = null)
    {
        Level = level;
        _arguments = arguments;
        Milestone = milestone;
        ScreenshotRequested = screenshot;
        SecurityEvent = securityEvent;
    }

    internal string? SecurityEvent { get; }

    /// <summary>
    /// Effective telemetry level. The capture level override, an enclosing Set Capture Level, the first matching
    /// activity rule and the volume policy select it in this order. The machine limit can lower it.
    /// </summary>
    public ActivityTelemetryLevel Level { get; }

    /// <summary>A static business step name supplied by the project, if any.</summary>
    public string? Milestone { get; }

    /// <summary>Activity opt-in only. A screenshot provider must also require process consent.</summary>
    public bool ScreenshotRequested { get; }

    /// <summary>Whether to emit an individual automatic activity event for the given tracking state.</summary>
    public bool ShouldEmit(string state) => Level switch
    {
        ActivityTelemetryLevel.Off or ActivityTelemetryLevel.Summary => false,
        ActivityTelemetryLevel.Errors => state == ActivityStates.Faulted,
        _ => true,
    };

    internal static ActivityTelemetryLevel ParseLevel(string? name) => name switch
    {
        "Inherit" => ActivityTelemetryLevel.Inherit,
        "Off" => ActivityTelemetryLevel.Off,
        "Summary" => ActivityTelemetryLevel.Summary,
        "Errors" => ActivityTelemetryLevel.Errors,
        "Span" => ActivityTelemetryLevel.Span,
        "Span+Arguments" => ActivityTelemetryLevel.SpanWithArguments,
        _ => throw new FormatException("Choose Inherit, Off, Summary, Errors, Span or Span+Arguments."),
    };

    internal ActivitySettings WithDefault(ActivityTelemetryLevel level) =>
        Level != ActivityTelemetryLevel.Inherit || level == ActivityTelemetryLevel.Inherit
            ? this : new(level, _arguments, Milestone, ScreenshotRequested, SecurityEvent);

    private ActivitySettings?[]? _levels;

    // There are only a few levels. Keep the variant for each, so that dispatch does not allocate.
    internal ActivitySettings At(ActivityTelemetryLevel level) => level == Level ? this :
        (_levels ??= new ActivitySettings?[(int)ActivityTelemetryLevel.SpanWithArguments + 1])[(int)level] ??=
            new(level, _arguments, Milestone, ScreenshotRequested, SecurityEvent);

    internal bool AllowsArgument(string name, bool requireList = false) =>
        Level is ActivityTelemetryLevel.Inherit or ActivityTelemetryLevel.SpanWithArguments &&
        (_arguments?.Contains(name) ?? !requireList);

    internal ActivitySettings SafeFor(ValueRedaction policy)
    {
        if (Milestone == null) return this;
        var text = policy.IsSensitiveName("Milestone") ? null : policy.TryWrite(Milestone);
        return text == Milestone ? this : new(Level, _arguments, text, ScreenshotRequested, SecurityEvent);
    }
}
