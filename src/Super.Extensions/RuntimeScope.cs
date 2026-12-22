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

    internal static Action<string, TraceEventType> CaptureLogger(string code = "")
    {
        if (Host is not { } runtime) return (message, level) => DiagnosticLog.Write(null, code, message, level);
        var host = new WeakReference<IExecutorRuntime>(runtime);
        var configuration = Settings is RunConfiguration resolver ? new WeakReference<RunConfiguration>(resolver) : null;
        return (message, level) =>
        {
            if (configuration != null)
            {
                // A background worker may outlive its binding. Never log without
                // the rules that protected its original settings.
                if (!configuration.TryGetTarget(out var current)) return;
                if (code.Length > 0 && !current.Health.Allow(code, 3)) return;
                message = current.Scrub(message);
            }
            if (host.TryGetTarget(out var target)) DiagnosticLog.Write(target, code, message, level);
        };
    }

    // Uncoded messages can originate with callers. Keep the existing Robot text and
    // never publish them to the process-wide diagnostic source.
    internal static void LogTo(IExecutorRuntime? runtime, string message, TraceEventType level = TraceEventType.Information) =>
        DiagnosticLog.Write(runtime, string.Empty, message, level);
}
