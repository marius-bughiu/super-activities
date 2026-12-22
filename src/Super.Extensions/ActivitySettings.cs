using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>Requested telemetry detail for an activity. No level enables capture by itself.</summary>
public enum ActivityTelemetryLevel
{
    Inherit,
    Off,
    Summary,
    Errors,
    Span,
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
        HashSet<string>? arguments = null, string? milestone = null, bool screenshot = false)
    {
        Level = level;
        _arguments = arguments;
        Milestone = milestone;
        ScreenshotRequested = screenshot;
    }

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

    internal bool AllowsArgument(string name) =>
        Level is ActivityTelemetryLevel.Inherit or ActivityTelemetryLevel.SpanWithArguments &&
        (_arguments == null || _arguments.Contains(name));
}
