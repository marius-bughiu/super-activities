using System.Activities;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

public static partial class SuperExtensions
{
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
        app.Extensions.Add(() => new ExtensionDispatchTrackingParticipant(root, captureArguments, registry, projectSettings));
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
        invoker.Extensions.Add(() => new ExtensionDispatchTrackingParticipant(root, captureArguments, registry, projectSettings));
        return invoker;
    }

    /// <summary>Returns the current dispatcher's read-only extensions, or an empty list before initialization.</summary>
    public static IReadOnlyList<IActivityExtension> ForRun(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            if (DispatcherFor(context) is { } dispatcher) return dispatcher.Extensions;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // The live hook may be unavailable on this host. Never fall back to another run.
        }
        return Array.Empty<IActivityExtension>();
    }

    internal static ExtensionDispatchTrackingParticipant? DispatcherFor(ActivityContext context)
    {
        var key = AttachKey(context);
        if (key is ExtensionDispatchTrackingParticipant registered) return registered;
        return _attached.TryGetValue(key, out var record) ? record.Dispatcher : null;
    }
}
