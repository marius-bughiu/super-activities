using System.Activities;
using System.Activities.Tracking;
using System.Reflection;

namespace Super.Extensions;

/// <summary>
/// Reaches into the live CoreWF executor (via reflection over UiPath.Workflow internals) from inside a
/// running activity, and attaches a <see cref="TrackingParticipant"/> to the workflow instance's tracking
/// pipeline. Only used when there is no usable provider or host registration.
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
        const string flagStep = "turn on tracking";
        const string flagMember = "WorkflowInstance.HasTrackingParticipant";
        var providerField = Resolver.FindField(hostType, "_trackingProvider")
            ?? throw Missing("find the tracking provider", providerMember);
        if (providerField.IsInitOnly || providerField.FieldType.FullName != "System.Activities.Tracking.TrackingProvider")
            throw new SuperAttachException("find the tracking provider", providerMember,
                $"{providerMember} is not a writable tracking provider field.");

        var provider = Invoke("find the tracking provider", providerMember, () => providerField.GetValue(host));
        if (provider is not null)
        {
            // The host tracks already, as the Robot does: CoreWF turns tracking on whenever it creates a
            // provider. A provider with tracking off, or not confirmed on, is one a failed attach had to leave
            // behind, and joining it would report an attach that delivers nothing.
            var readFlag = Resolver.FindProperty(hostType, "HasTrackingParticipant")?.GetGetMethod(nonPublic: true);
            switch (readFlag is null ? true : ReadTracking(host, readFlag))
            {
                case false:
                    throw new SuperAttachException(flagStep, flagMember, "Tracking is off for this workflow's tracking provider, which an earlier failed attach left behind.");
                case null:
                    throw new SuperAttachException(flagStep, flagMember, $"{flagMember} could not be read, so tracking for this workflow's tracking provider can't be confirmed.");
            }

            AddParticipant(provider, participant);
            return;
        }

        // The host configured no tracking. CoreWF tracks only while WorkflowInstance.HasTrackingParticipant
        // is true, so without a way to turn it on the participant would never get a record: give up before
        // touching the host.
        var flag = Resolver.FindProperty(hostType, "HasTrackingParticipant")
            ?? throw Missing(flagStep, flagMember);
        var setFlag = flag.GetSetMethod(nonPublic: true)
            ?? throw new SuperAttachException(flagStep, flagMember, $"{flagMember} has no setter in this UiPath.Workflow build.");
        var getFlag = flag.GetGetMethod(nonPublic: true)
            ?? throw new SuperAttachException(flagStep, flagMember, $"{flagMember} has no getter in this UiPath.Workflow build, so tracking could not be confirmed on.");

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
            if (Invoke(flagStep, flagMember, () => getFlag.Invoke(host, null)) is not true)
            {
                throw new SuperAttachException(flagStep, flagMember, $"{flagMember} did not read as true after it was set (it stayed false), so CoreWF would not track.");
            }
        }
        catch
        {
            // Leave the host as we found it: tracking off and no provider. CoreWF reads the provider whenever
            // tracking is on and a missing one aborts the run, so the provider goes only once tracking reads
            // as off. If that can't be confirmed, the provider stays and the caller stops the participant in it.
            if (TrackingIsOff(host, getFlag)
                || (TryRun(() => setFlag.Invoke(host, new object[] { false })) && TrackingIsOff(host, getFlag)))
            {
                TryRun(() => providerField.SetValue(host, null));
            }
            throw;
        }
    }

    /// <summary>Whether tracking reads as off; false when it can't be read.</summary>
    internal static bool TrackingIsOff(object host, MethodInfo? getFlag)
        => getFlag is not null && ReadTracking(host, getFlag) == false;

    /// <summary>Reads HasTrackingParticipant; null when it can't be read. Fatal exceptions propagate.</summary>
    internal static bool? ReadTracking(object host, MethodInfo getFlag)
    {
        try
        {
            return getFlag.Invoke(host, null) is bool on ? on : null;
        }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            return null;
        }
    }

    /// <summary>
    /// Best-effort rollback step: false when it fails, because the original failure is the one to report.
    /// Fatal exceptions propagate, also when reflection wrapped them.
    /// </summary>
    internal static bool TryRun(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            return false;
        }
    }

    private static void AddParticipant(object provider, TrackingParticipant participant)
    {
        const string step = "add the tracking participant";
        const string member = "TrackingProvider.AddParticipant";
        var addParticipant = Resolver.FindMethod(provider.GetType(), "AddParticipant")
            ?? throw Missing(step, member);
        if (addParticipant.ReturnType != typeof(void) || addParticipant.ContainsGenericParameters ||
            addParticipant.GetParameters() is not [var parameter] || parameter.ParameterType != typeof(TrackingParticipant))
            throw new SuperAttachException(step, member, $"{member} must accept a single tracking participant and return void.");
        Invoke(step, member, () => addParticipant.Invoke(provider, new object[] { participant }));
    }

    internal static object GetHost(ActivityContext context)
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
        catch (Exception ex) when (ex is not SuperAttachException)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            var cause = ExceptionGuard.Unwrap(ex);
            var verb = ReferenceEquals(cause, ex) ? "failed with" : "threw";
            throw new SuperAttachException(step, member, $"{member} {verb} {cause.GetType().FullName}: {ExceptionGuard.SafeMessage(cause)}", cause);
        }
    }
}
