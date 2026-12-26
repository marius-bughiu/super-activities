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

    // The arguments that the operator's policy permits at most. Null permits all that the project does.
    private HashSet<string>? _permitted;

    /// <summary>The level that the operator's policy permits at most. It also limits an override and a scope.</summary>
    internal ActivityTelemetryLevel Cap { get; private init; }

    internal string? SecurityEvent { get; }

    /// <summary>
    /// Effective telemetry level. The capture level override, an enclosing Set Capture Level, the first matching
    /// activity rule and the volume policy select it in this order. The machine limit and the operator's policy can
    /// lower it.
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
            Copy(level, Milestone);

    private ActivitySettings Copy(ActivityTelemetryLevel level, string? milestone) =>
        new(level, _arguments, milestone, ScreenshotRequested, SecurityEvent) { Cap = Cap, _permitted = _permitted };

    /// <summary>These settings with those of a rule in the operator's policy as their ceiling.</summary>
    internal ActivitySettings Under(ActivitySettings ceiling) => new(Level, _arguments, Milestone, ScreenshotRequested, SecurityEvent)
        { Cap = ceiling.Level, _permitted = ceiling._arguments ?? new() };

    /// <summary>Whether this asks for more than the ceiling permits. A level of Inherit asks for nothing in particular.</summary>
    internal bool Exceeds(ActivitySettings ceiling) => ceiling.Level != ActivityTelemetryLevel.Inherit && Level > ceiling.Level ||
        _arguments?.All(name => ceiling._arguments?.Contains(name) == true) == false;

    internal bool AllowsArgument(string name, bool requireList = false) =>
        Level is ActivityTelemetryLevel.Inherit or ActivityTelemetryLevel.SpanWithArguments &&
        (_arguments?.Contains(name) ?? !requireList) && _permitted?.Contains(name) != false;

    internal ActivitySettings SafeFor(ValueRedaction policy)
    {
        if (Milestone == null) return this;
        var text = policy.IsSensitiveName("Milestone") ? null : policy.TryWrite(Milestone);
        return text == Milestone ? this : Copy(Level, text);
    }
}
