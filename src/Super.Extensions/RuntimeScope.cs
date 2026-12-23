using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// Scope synchronous extension construction and callbacks to their own executor. Nested workflows
/// restore the caller's bindings. Background work must explicitly capture its own weak logger.
/// </summary>
internal readonly ref struct RuntimeScope
{
    [ThreadStatic] private static Bindings _current;
    private readonly Bindings _previous;
    private readonly record struct Bindings(IExecutorRuntime? Host, IActivitiesSettingsReader? Settings,
        ActivityContext? Activation, Func<Type, object?>? Reload,
        ExtensionDispatchTrackingParticipant? Dispatcher = null, ExtensionExecutionContext? Terminal = null);

    internal RuntimeScope(IExecutorRuntime? host, IActivitiesSettingsReader? settings = null,
        ActivityContext? activation = null, Func<Type, object?>? reload = null)
    {
        _previous = _current;
        _current = new(host, settings, activation, reload);
    }

    internal RuntimeScope(ExtensionDispatchTrackingParticipant dispatcher, ExtensionExecutionContext context)
    {
        _previous = _current;
        _current = _previous with { Dispatcher = dispatcher, Terminal = context };
    }

    internal static ExtensionDispatchTrackingParticipant? Dispatcher => _current.Dispatcher;
    internal static ExtensionExecutionContext? Terminal => _current.Terminal;

    public void Dispose() => _current = _previous;

    internal static IExecutorRuntime? Host => _current.Host;
    internal static IActivitiesSettingsReader? Settings => _current.Settings;
    internal static T? GetActivationExtension<T>() where T : class =>
        _current.Activation?.GetExtension<T>() ?? _current.Reload?.Invoke(typeof(T)) as T;

    internal static void Log(string message, TraceEventType level = TraceEventType.Information) =>
        LogTo(Host, message, level);

    internal static Action<string, TraceEventType> CaptureLogger()
    {
        if (Host is not { } runtime) return static (_, _) => { };
        var host = new WeakReference<IExecutorRuntime>(runtime);
        var configuration = Settings is RunConfiguration resolver ? new WeakReference<RunConfiguration>(resolver) : null;
        return (message, level) =>
        {
            if (configuration != null)
            {
                // A background worker may outlive its binding. Never log without
                // the rules that protected its original settings.
                if (!configuration.TryGetTarget(out var current)) return;
                message = current.Scrub(message);
            }
            if (host.TryGetTarget(out var target)) LogTo(target, message, level);
        };
    }

    internal static void LogTo(IExecutorRuntime? runtime, string message, TraceEventType level = TraceEventType.Information)
    {
        try
        {
            if (Settings is RunConfiguration resolver && ReferenceEquals(runtime, Host))
                message = resolver.Scrub(message);
            runtime?.LogMessage(new LogMessage { EventType = level, Message = "[SuperExtensions] " + message });
        }
        catch
        {
            // Diagnostics must never break a workflow.
        }
    }
}
