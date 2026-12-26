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
        ExtensionDispatchTrackingParticipant? Dispatcher = null, ExtensionExecutionContext? Terminal = null,
        OutboundHttp.Registration? Registration = null, bool Protects = false, bool ShowsExceptions = false, bool Active = true);

    internal RuntimeScope(IExecutorRuntime? host, IActivitiesSettingsReader? settings = null,
        ActivityContext? activation = null, Func<Type, object?>? reload = null,
        OutboundHttp.Registration? registration = null, ExtensionDispatchTrackingParticipant? dispatcher = null,
        bool protects = false, bool showsExceptions = false)
    {
        _previous = _current;
        _current = new(host, settings, activation, reload, Dispatcher: dispatcher, Registration: registration, Protects: protects, ShowsExceptions: showsExceptions);
    }

    internal RuntimeScope(ExtensionDispatchTrackingParticipant dispatcher, ExtensionExecutionContext context)
    {
        _previous = _current;
        _current = _previous with { Dispatcher = dispatcher, Terminal = context };
    }

    /// <summary>
    /// Whether this thread runs an extension's constructor, callback or cleanup instead of the workflow or the
    /// caller's code. There is no dispatcher while extensions are created and released.
    /// </summary>
    internal static bool Active => _current.Active;
    internal static ExtensionDispatchTrackingParticipant? Dispatcher => _current.Dispatcher;
    /// <summary>Whether filtered text must not contain a credential that the run knows.</summary>
    internal static bool Protects => _current.Protects || _current.Dispatcher?.ProtectingRecords == true;
    /// <summary>Whether an exception in a value loses its message. Protected records have their own rule for the messages.</summary>
    internal static bool HidesExceptions => _current.Dispatcher?.ProtectingRecords == true && !_current.ShowsExceptions;
    internal static ExtensionExecutionContext? Terminal => _current.Terminal;
    internal static OutboundHttp.Registration? Registration => _current.Registration;

    public void Dispose() => _current = _previous;

    internal static IExecutorRuntime? Host => _current.Host;
    internal static IActivitiesSettingsReader? Settings => _current.Settings;
    internal static T? GetActivationExtension<T>() where T : class =>
        _current.Activation?.GetExtension<T>() ?? _current.Reload?.Invoke(typeof(T)) as T;

    internal static void Log(string message, TraceEventType level = TraceEventType.Information) =>
        LogTo(Host, message, level);

    internal static Action<string, TraceEventType> CaptureLogger(string code = "")
    {
        var host = Host is { } runtime ? new WeakReference<IExecutorRuntime>(runtime) : null;
        var configuration = Settings is RunConfiguration resolver ? new WeakReference<RunConfiguration>(resolver) : null;
        long unboundReports = 0;
        return (message, level) =>
        {
            if (configuration != null)
            {
                // A background worker may outlive its binding. Never log without
                // the rules that protected its original settings.
                if (!configuration.TryGetTarget(out var current)) return;
                if (code.Length > 0 && !current.Health.Allow(code)) return;
                if (host != null) message = current.Scrub(message);
            }
            // A sender created outside any run has no shared budget. Bound its own warnings.
            else if (code.Length > 0 && Interlocked.Increment(ref unboundReports) > 3) return;

            if (host == null) DiagnosticLog.Write(null, code, message, level);
            else if (host.TryGetTarget(out var target)) DiagnosticLog.Write(target, code, message, level);
        };
    }

    // Uncoded messages can originate with callers. Keep the existing Robot text and
    // never publish them to the process-wide diagnostic source.
    internal static void LogTo(IExecutorRuntime? runtime, string message, TraceEventType level = TraceEventType.Information) =>
        DiagnosticLog.Write(runtime, string.Empty, message, level);
}
