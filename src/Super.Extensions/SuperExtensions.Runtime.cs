using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>Log to this activity's executor, even before Super Initialize. No-op without a Robot logger.</summary>
    public static void Log(ActivityContext context, string message, TraceEventType level = TraceEventType.Information)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.LogMessage) == true)
            {
                var settings = StateFor(context).Binding;
                RuntimeScope.LogTo(runtime, settings?.Scrub(message) ?? message, level);
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A host without the optional logging API must still run this activity.
        }
    }

    /// <summary>
    /// Write a documented Super diagnostic to the sending activity's Robot. When logging is
    /// unavailable only a valid SUPER-Dnnn code can reach the process-wide event source.
    /// </summary>
    public static void LogDiagnostic(ActivityContext context, string code, string message,
        TraceEventType level = TraceEventType.Warning) => WriteDiagnostic(context, code, message, level, limited: true);

    // For an event that must stay visible each time, such as an exception thrown on purpose. The caller bounds the number.
    internal static void LogEachDiagnostic(ActivityContext context, string code, string message) =>
        WriteDiagnostic(context, code, message, TraceEventType.Warning, limited: false);

    private static void WriteDiagnostic(ActivityContext context, string code, string message, TraceEventType level, bool limited)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(code);
        try
        {
            var state = StateFor(context);
            if (limited && !state.Health.Allow(code)) return;
            DiagnosticLog.Write(context.GetExtension<IExecutorRuntime>(), code,
                state.Binding?.Scrub(message) ?? message, level);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            DiagnosticLog.Write(null, code, string.Empty, level);
        }
    }

    /// <summary>Settings for the extension currently being constructed or dispatched on this thread.</summary>
    public static IActivitiesSettingsReader? CurrentSettings => RuntimeScope.Settings;

    /// <summary>
    /// Resolve a WF service supplied by an activity's default extension provider during synchronous
    /// Super Initialize discovery. Outside that scope returns null. Never retain a workflow service
    /// in a shared client.
    /// </summary>
    public static T? GetActivationExtension<T>() where T : class => RuntimeScope.GetActivationExtension<T>();

    /// <summary>Capture in an extension constructor for diagnostics from its background worker.</summary>
    public static Action<string, TraceEventType> CaptureLogger() => RuntimeScope.CaptureLogger();

    /// <summary>Capture a weak logger for a documented Super diagnostic, with a code-only fallback.</summary>
    public static Action<string, TraceEventType> CaptureLogger(string diagnosticCode)
    {
        ArgumentNullException.ThrowIfNull(diagnosticCode);
        return RuntimeScope.CaptureLogger(diagnosticCode);
    }

    /// <summary>Check the project's discovery allow-list before using an extension outside discovery.</summary>
    public static bool IsExtensionAllowed<T>(IActivitiesSettingsReader? settings) where T : IActivityExtension
    {
        // An unreadable list fails closed. Never direct a diagnostic to a surrounding workflow.
        using var scope = new RuntimeScope((settings as RunConfiguration)?.Runtime, settings);
        return SuperExtensionsSettings.ReadAllowedExtensionTypes(settings)?.Contains(typeof(T).FullName!) ?? true;
    }

    /// <summary>Looks up the outcome of Super Initialize for a recent workflow instance.</summary>
    public static SuperAttachStatus? GetAttachStatus(Guid workflowInstanceId) => AttachStatusStore.Get(workflowInstanceId);

    /// <summary>Identity for this activity's workflow, or null until a dispatcher is installed.</summary>
    public static RunContext? ContextForRun(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return TryDispatcherFor(context)?.ContextFor(context.WorkflowInstanceId);
    }

    /// <summary>Installs one dispatcher per instance. Pass the application's own root definition.</summary>
    public static WorkflowApplication UseSuperExtensions(this WorkflowApplication app, Activity root, bool captureArguments = false)
        => app.UseSuperExtensions(root, Defaults, captureArguments);

    /// <summary>
    /// Installs a dispatcher with a snapshot of the supplied extensions. The caller owns their
    /// lifetime. Pass the application's own root and opt in to capture only when needed.
    /// Use <paramref name="projectSettings"/> for per-run redaction and the extension failure threshold.
    /// </summary>
    public static WorkflowApplication UseSuperExtensions(this WorkflowApplication app, Activity root,
        IEnumerable<IActivityExtension> extensions, bool captureArguments = false, IActivitiesSettingsReader? projectSettings = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(root);
        var registry = ExtensionRegistry.ForHost(extensions);
        app.Extensions.Add(() => ExtensionDispatchTrackingParticipant.ForHost(root, captureArguments, registry, projectSettings));
        return app;
    }

    /// <summary>Installs one dispatcher per invocation. Pass the invoker's own root definition.</summary>
    public static WorkflowInvoker UseSuperExtensions(this WorkflowInvoker invoker, Activity root, bool captureArguments = false)
        => invoker.UseSuperExtensions(root, Defaults, captureArguments);

    /// <summary>
    /// Takes a snapshot at registration. Each invocation gets its own dispatcher and failure
    /// counts. The host owns the supplied instances and must keep them alive across invocations.
    /// Use <paramref name="projectSettings"/> for per-run redaction and the extension failure threshold.
    /// </summary>
    public static WorkflowInvoker UseSuperExtensions(this WorkflowInvoker invoker, Activity root,
        IEnumerable<IActivityExtension> extensions, bool captureArguments = false, IActivitiesSettingsReader? projectSettings = null)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        ArgumentNullException.ThrowIfNull(root);
        var registry = ExtensionRegistry.ForHost(extensions);
        invoker.Extensions.Add(() => ExtensionDispatchTrackingParticipant.ForHost(root, captureArguments, registry, projectSettings));
        return invoker;
    }

    /// <summary>Returns the current dispatcher's read-only extensions, or an empty list before initialization.</summary>
    public static IReadOnlyList<IActivityExtension> ForRun(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return TryDispatcherFor(context)?.Extensions is { } extensions ? extensions : Array.Empty<IActivityExtension>();
    }

    internal static ExtensionDispatchTrackingParticipant? TryDispatcherFor(ActivityContext context, bool requireReady = true)
    {
        try { return DispatcherFor(context) is { } dispatcher && (!requireReady || dispatcher.Ready) ? dispatcher : null; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // The live hook may be unavailable on this host. Never fall back to another run.
            return null;
        }
    }

    internal static ExtensionDispatchTrackingParticipant? DispatcherFor(ActivityContext context)
    {
        var key = AttachKey(context);
        if (key is ExtensionDispatchTrackingParticipant registered) return registered;
        return _attached.TryGetValue(key, out var record) ? record.Dispatcher : null;
    }
}
