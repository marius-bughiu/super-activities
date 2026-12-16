using System.Activities;
using System.Activities.Tracking;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Super.Extensions;

/// <summary>
/// Reaches into the live CoreWF executor (via reflection over UiPath.Workflow internals) from inside a
/// running activity, and attaches a <see cref="TrackingParticipant"/> to the workflow instance's tracking
/// pipeline. This lets the framework instrument every subsequent activity even in hosts (e.g. the UiPath
/// Robot) that never call our public wire-up, because the Robot still runs on CoreWF.
///
/// Internals used (UiPath.Workflow 6.0.x): ActivityContext._executor -> ActivityExecutor._host ->
/// WorkflowInstance.{WorkflowDefinition, _trackingProvider, HasTrackingParticipant} and
/// TrackingProvider.AddParticipant. If a host runs with no tracking participant, we create the provider
/// and turn HasTrackingParticipant on so records start flowing.
///
/// A Robot update can rename any of these. Every failure is reported as a <see cref="SuperAttachException"/>
/// that names the step and the member, so <see cref="SuperInitialize"/> can decide whether to continue.
/// </summary>
internal static class LiveExecutionHook
{
    /// <summary>Member lookup; tests replace it to simulate a runtime build where a member is missing.</summary>
    internal static IHookMemberResolver Resolver { get; set; } = ReflectionHookMemberResolver.Instance;

    public static Activity GetRootActivity(ActivityContext context)
    {
        const string step = "resolve the root activity";
        var host = GetHost(context);
        var property = Resolver.FindProperty(host.GetType(), "WorkflowDefinition")
            ?? throw Missing(step, "WorkflowInstance.WorkflowDefinition");
        return Invoke(step, "WorkflowInstance.WorkflowDefinition", () => property.GetValue(host)) as Activity
            ?? throw new SuperAttachException(step, "WorkflowInstance.WorkflowDefinition", "WorkflowInstance.WorkflowDefinition returned no activity.");
    }

    /// <summary>
    /// Adds the participant to the workflow's tracking provider. When the host configured no tracking,
    /// creates a provider for it and turns tracking on. On failure the host is left as it was.
    /// </summary>
    public static void AddTrackingParticipant(ActivityContext context, TrackingParticipant participant)
    {
        var host = GetHost(context);
        var hostType = host.GetType();

        const string providerMember = "WorkflowInstance._trackingProvider";
        var providerField = Resolver.FindField(hostType, "_trackingProvider")
            ?? throw Missing("find the tracking provider", providerMember);

        var provider = Invoke("find the tracking provider", providerMember, () => providerField.GetValue(host));
        if (provider is not null)
        {
            // The host tracks already, as the Robot does. CoreWF turned tracking on when it created this
            // provider, so adding the participant is enough.
            AddParticipant(provider, participant);
            return;
        }

        // The host configured no tracking. CoreWF tracks only while WorkflowInstance.HasTrackingParticipant
        // is true, so without a way to turn it on the participant would never get a record: give up before
        // touching the host.
        const string flagStep = "turn on tracking";
        const string flagMember = "WorkflowInstance.HasTrackingParticipant";
        var flag = Resolver.FindProperty(hostType, "HasTrackingParticipant")
            ?? throw Missing(flagStep, flagMember);
        var setFlag = flag.GetSetMethod(nonPublic: true)
            ?? throw new SuperAttachException(flagStep, flagMember, $"{flagMember} has no setter in this UiPath.Workflow build.");
        var getFlag = flag.GetGetMethod(nonPublic: true);

        // Add the participant before installing the provider: CoreWF flushes an installed provider after
        // every work item, and a provider without participants fails that flush and aborts the run.
        const string createStep = "create the tracking provider";
        var root = GetRootActivity(context);
        var created = Invoke(createStep, "TrackingProvider(Activity)", () => Activator.CreateInstance(providerField.FieldType, root))
            ?? throw new SuperAttachException(createStep, "TrackingProvider(Activity)", "Could not construct TrackingProvider.");
        AddParticipant(created, participant);

        Invoke(createStep, providerMember, () =>
        {
            providerField.SetValue(host, created);
            return null;
        });

        try
        {
            Invoke(flagStep, flagMember, () => setFlag.Invoke(host, new object[] { true }));

            // A setter that has no effect would leave tracking off without an error.
            if (getFlag is not null && Invoke(flagStep, flagMember, () => getFlag.Invoke(host, null)) is false)
            {
                throw new SuperAttachException(flagStep, flagMember, $"{flagMember} stayed false after it was set, so CoreWF would not track.");
            }
        }
        catch
        {
            // Leave the host as we found it: tracking off and no provider. Tracking must be off before the
            // provider goes, because CoreWF reads the provider whenever tracking is on and a missing one
            // aborts the run. If tracking can't be turned off, the provider stays, and the caller stops the
            // participant in it.
            if (TrackingIsOff(host, getFlag) || TryRun(() => setFlag.Invoke(host, new object[] { false })))
            {
                TryRun(() => providerField.SetValue(host, null));
            }
            throw;
        }
    }

    private static bool TrackingIsOff(object host, MethodInfo? getFlag)
    {
        try
        {
            return getFlag is not null && getFlag.Invoke(host, null) is false;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }

    /// <summary>Best-effort rollback step; the original failure is the one to report.</summary>
    private static bool TryRun(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }

    private static void AddParticipant(object provider, TrackingParticipant participant)
    {
        const string step = "add the tracking participant";
        const string member = "TrackingProvider.AddParticipant";
        var addParticipant = Resolver.FindMethod(provider.GetType(), "AddParticipant")
            ?? throw Missing(step, member);
        Invoke(step, member, () => addParticipant.Invoke(provider, new object[] { participant }));
    }

    private static object GetHost(ActivityContext context)
    {
        const string step = "reach the workflow executor";
        const string executorMember = "ActivityContext._executor";
        var executorField = Resolver.FindField(typeof(ActivityContext), "_executor")
            ?? throw Missing(step, executorMember);
        var executor = Invoke(step, executorMember, () => executorField.GetValue(context))
            ?? throw new SuperAttachException(step, executorMember, "ActivityContext._executor was null.");

        const string hostMember = "ActivityExecutor._host";
        var hostField = Resolver.FindField(executor.GetType(), "_host")
            ?? throw Missing(step, hostMember);
        return Invoke(step, hostMember, () => hostField.GetValue(executor))
            ?? throw new SuperAttachException(step, hostMember, "ActivityExecutor._host was null.");
    }

    private static SuperAttachException Missing(string step, string member)
        => new(step, member, $"{member} was not found in this UiPath.Workflow build.");

    /// <summary>Runs a reflective call and reports any failure as a <see cref="SuperAttachException"/> naming the member.</summary>
    private static object? Invoke(string step, string member, Func<object?> call)
    {
        try
        {
            return call();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null && !ExceptionGuard.IsFatal(ex.InnerException))
        {
            throw new SuperAttachException(step, member, $"{member} threw {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}", ex.InnerException);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        catch (Exception ex) when (ex is not SuperAttachException && !ExceptionGuard.IsFatal(ex))
        {
            throw new SuperAttachException(step, member, $"{member} failed with {ex.GetType().FullName}: {ex.Message}", ex);
        }
    }
}
