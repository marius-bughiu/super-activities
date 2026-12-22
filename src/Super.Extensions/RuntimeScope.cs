using System.Diagnostics;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// Scope synchronous extension construction and callbacks to their own executor. Nested workflows
/// restore the caller's bindings. Background work must explicitly capture its own weak logger.
/// </summary>
internal readonly ref struct RuntimeScope
{
    [ThreadStatic] private static (IExecutorRuntime? Host, IActivitiesSettingsReader? Settings) _current;
    private readonly (IExecutorRuntime? Host, IActivitiesSettingsReader? Settings) _previous;

    internal RuntimeScope(IExecutorRuntime? host, IActivitiesSettingsReader? settings = null)
    {
        _previous = _current;
        _current = (host, settings);
    }

    public void Dispose() => _current = _previous;

    internal static IExecutorRuntime? Host => _current.Host;
    internal static IActivitiesSettingsReader? Settings => _current.Settings;

    internal static void Log(string message, TraceEventType level = TraceEventType.Information) =>
        LogTo(Host, message, level);

    internal static Action<string, TraceEventType> CaptureLogger() => CaptureLogger(Host);

    internal static Action<string, TraceEventType> CaptureLogger(IExecutorRuntime? runtime)
    {
        if (runtime == null) return static (_, _) => { };
        var host = new WeakReference<IExecutorRuntime>(runtime);
        return (message, level) =>
        {
            if (host.TryGetTarget(out var target)) LogTo(target, message, level);
        };
    }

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
