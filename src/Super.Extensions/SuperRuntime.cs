using System.Diagnostics;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// Ambient runtime state shared with extensions. <see cref="SuperInitialize"/> populates this from the
/// Robot host so extensions (e.g. App Insights) can read configuration and write diagnostics without a
/// dependency on the activity context.
/// </summary>
public static class SuperRuntime
{
    /// <summary>UiPath Project Settings reader (host-provided), or null when self-hosted.</summary>
    public static IActivitiesSettingsReader? ProjectSettings
    {
        get => _activation is { } current ? current.Settings : _settings;
        internal set => _settings = value;
    }

    /// <summary>The Robot executor runtime (host-provided), used for diagnostics logging.</summary>
    public static IExecutorRuntime? Host
    {
        get => _activation is { } current ? current.Host : _host;
        internal set => _host = value;
    }

    private static IActivitiesSettingsReader? _settings;
    private static IExecutorRuntime? _host;

    // Parameterless constructors read the activating job's settings, even if another job
    // starts in parallel. Do not flow the Robot host to a plugin's background tasks.
    [ThreadStatic] private static (IExecutorRuntime? Host, IActivitiesSettingsReader? Settings)? _activation;

    internal static T DuringActivation<T>(IExecutorRuntime? host, IActivitiesSettingsReader? settings, Func<T> activate)
    {
        var previous = _activation;
        _activation = (host, settings);
        try { return activate(); }
        finally { _activation = previous; }
    }

    /// <summary>
    /// Outcome of the last Super Initialize in this process: Attached, or Failed with the step, member and
    /// reason. Null until Super Initialize has run. With several workflows in one process, use
    /// <see cref="GetAttachStatus(Guid)"/> for a specific run.
    /// </summary>
    public static SuperAttachStatus? AttachStatus { get; internal set; }

    /// <summary>
    /// Outcome of Super Initialize in the given workflow run (an extension sees the id as
    /// <see cref="ExtensionExecutionContext.WorkflowInstanceId"/>). Null when Super Initialize has not run in
    /// it. The most recent runs in this process are kept.
    /// </summary>
    public static SuperAttachStatus? GetAttachStatus(Guid workflowInstanceId) => AttachStatusStore.Get(workflowInstanceId);

    /// <summary>Writes a diagnostic line to the Robot/Studio log (visible in Output / Orchestrator).</summary>
    public static void Log(string message, TraceEventType level = TraceEventType.Information)
        => LogTo(Host, message, level);

    /// <summary>
    /// Capture during extension activation to log from background workers to this job alone.
    /// The callback does not keep the Robot alive and becomes a no-op if it disappears.
    /// </summary>
    public static Action<string, TraceEventType> CaptureLogger()
    {
        if (Host is not { } runtime) return static (_, _) => { };
        var host = new WeakReference<IExecutorRuntime>(runtime);
        return (message, level) =>
        {
            if (host.TryGetTarget(out var target)) LogTo(target, message, level);
        };
    }

    /// <summary>Writes a diagnostic line through a specific run's runtime, such as the one Super Initialize bound.</summary>
    internal static void LogTo(IExecutorRuntime? runtime, string message, TraceEventType level = TraceEventType.Information)
    {
        try
        {
            runtime?.LogMessage(new LogMessage { EventType = level, Message = "[SuperExtensions] " + message });
        }
        catch
        {
            // Diagnostics must never break a workflow.
        }
    }
}
