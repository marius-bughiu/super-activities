using System.Activities;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>
    /// Attaches the extension dispatcher to the workflow that is currently executing, by reaching into
    /// the live CoreWF executor via reflection. Call this from inside a running activity (e.g. an
    /// "initialize" activity placed at the start of the workflow) when the host does not call
    /// <see cref="UseSuperExtensions(WorkflowApplication, Activity, bool)"/> itself — notably the UiPath
    /// Robot. Every activity scheduled after this point is dispatched to the registered extensions.
    /// </summary>
    /// <exception cref="SuperAttachException">A CoreWF member the hook needs is missing or failed.</exception>
    public static void AttachToCurrentWorkflow(ActivityContext context, bool captureArguments = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        AttachCore(context, captureArguments);
    }

    /// <summary>
    /// Attaches the dispatcher. Returns a reason when it attached but events may not arrive, otherwise null.
    /// </summary>
    /// <param name="settings">This run's project settings; null falls back to <see cref="SuperRuntime.ProjectSettings"/>.</param>
    internal static string? AttachCore(ActivityContext context, bool captureArguments, IActivitiesSettingsReader? settings = null)
    {
        var root = LiveExecutionHook.GetRootActivity(context);
        var failures = new ExtensionFailureTracker(SuperExtensionsSettings.ReadFailureThreshold(settings ?? SuperRuntime.ProjectSettings));
        var participant = new ExtensionDispatchTrackingParticipant(root, captureArguments, failures);
        return LiveExecutionHook.AddTrackingParticipant(context, participant);
    }
}
