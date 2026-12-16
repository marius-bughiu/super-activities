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
        AttachCore(context, captureArguments, SuperRuntime.ProjectSettings);
    }

    /// <summary>Attaches the dispatcher to the running workflow.</summary>
    /// <param name="settings">This run's project settings, for the failure threshold; null means defaults.</param>
    internal static void AttachCore(ActivityContext context, bool captureArguments, IActivitiesSettingsReader? settings)
    {
        var root = LiveExecutionHook.GetRootActivity(context);
        var failures = new ExtensionFailureTracker(SuperExtensionsSettings.ReadFailureThreshold(settings));
        var participant = new ExtensionDispatchTrackingParticipant(root, captureArguments, failures);
        try
        {
            LiveExecutionHook.AddTrackingParticipant(context, participant);
        }
        catch
        {
            // The hook undoes what it can, but may have to leave the participant in a provider: a failed
            // attach must deliver nothing.
            participant.Stop();
            throw;
        }
    }
}
