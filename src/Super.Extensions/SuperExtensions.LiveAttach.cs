using System.Activities;
using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    // Key by the per-instance dispatcher or, for the compatibility hook only, the CoreWF host.
    // A reloaded workflow gets a new participant even when the workflow ID is unchanged.
    private static readonly ConditionalWeakTable<object, AttachRecord> _attached = new();

    /// <summary>
    /// Confirms an existing dispatcher or uses the compatibility hook on a running workflow.
    /// This installs the observer only. Use <see cref="SuperInitialize"/> for early registration
    /// and project extension discovery.
    /// </summary>
    /// <remarks>
    /// A workflow instance gets one dispatcher. Once one is attached, calling this again in the same
    /// instance does nothing, and so does calling it in a workflow whose host registered the dispatcher
    /// with UseSuperExtensions: a second dispatcher would repeat every event. The dispatcher already in
    /// place keeps its own <paramref name="captureArguments"/> setting. A new registration resolves
    /// the failure threshold and capture rules before enabling callbacks. If configuration fails,
    /// callbacks stay off and a later <see cref="SuperInitialize"/> can retry with workflow inputs.
    /// </remarks>
    /// <exception cref="SuperAttachException">A CoreWF member the hook needs is missing or failed.</exception>
    public static void AttachToCurrentWorkflow(ActivityContext context, bool captureArguments = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configuration = Configuration(context);
        if (configuration.Disabled || configuration.Failed) return;
        var existing = DispatcherFor(context);
        if (existing != null && (!existing.IsProvider || existing.Ready || existing.Initialized)) return;

        using var scope = new RuntimeScope(configuration.Runtime, configuration);
        // Settings readers can fall back to defaults after a failed asset lookup. Check the
        // resolver before installing a late hook or replaying an unbound provider's records.
        var threshold = SuperExtensionsSettings.ReadFailureThreshold(configuration);
        var policy = CapturePolicy.Create(configuration, CapturePolicy.SelfHostedProjectDirectory(), configuration.Runtime);
        if (configuration.Failed)
        {
            existing?.Suspend();
            return;
        }
        var (_, record) = AttachCore(context, captureArguments, configuration);
        configuration.Health.Observe(record.Dispatcher);
        record.Dispatcher.ApplyConfiguration(configuration, policy, threshold);
        record.Dispatcher.BindProvider(captureArguments);
    }

    /// <summary>Attaches the dispatcher to the running workflow, unless it has one already.</summary>
    /// <param name="context">The currently executing activity.</param>
    /// <param name="captureArguments">Whether a new dispatcher may capture filtered arguments.</param>
    /// <param name="settings">Project settings for this run, or null for the defaults.</param>
    /// <returns>What happened, and the record of the workflow's dispatcher.</returns>
    /// <param name="pending">Subscriptions available before a late compatibility registration.</param>
    internal static (AttachOutcome Outcome, AttachRecord Record) AttachCore(ActivityContext context, bool captureArguments, IActivitiesSettingsReader? settings, ExtensionRegistry? pending = null)
    {
        var key = AttachKey(context);
        if (key is ExtensionDispatchTrackingParticipant registered)
            return ConfirmRegistration(registered);
        if (_attached.TryGetValue(key, out var existing)) return (AttachOutcome.AlreadyAttached, existing);

        var root = LiveExecutionHook.GetRootActivity(context);
        var selected = settings is RunConfiguration { HasExclusions: true } config
            ? ExtensionRegistry.ForHost(Defaults.Where(e => !config.IsDisabled(ExtensionDiscovery.ImplementationType(e))))
            : Defaults;
        var participant = new ExtensionDispatchTrackingParticipant(root, captureArguments, selected, settings);
        try
        {
            if (pending != null) participant.Subscribe(pending);
            LiveExecutionHook.AddTrackingParticipant(context, participant);
        }
        catch
        {
            // The hook undoes what it can, but may have to leave the participant in a provider: a failed
            // attach must deliver nothing. Nothing is recorded, so a later call tries again.
            participant.Stop();
            throw;
        }

        var record = new AttachRecord(participant, SuperAttachPath.Reflection);
        _attached.AddOrUpdate(key, record);
        // CoreWF reads the profile of a late participant with the next record. An idle provider lets none
        // through, so without this one the new participant would never start.
        if (context.GetExtension<ExtensionDispatchTrackingParticipant>() is { Declined: true })
        {
            var signal = new CustomTrackingRecord("Super.Attached", System.Diagnostics.Tracing.EventLevel.Verbose);
            if (context is CodeActivityContext code) code.Track(signal);
            else (context as NativeActivityContext)?.Track(signal);
        }
        if (context.GetExtension<ScopeBinding>() is { } binding) binding.Fallback = participant;
        return (AttachOutcome.Attached, record);
    }

    internal static (AttachOutcome Outcome, AttachRecord Record) ConfirmRegistration(ExtensionDispatchTrackingParticipant dispatcher)
    {
        if (_attached.TryGetValue(dispatcher, out var existing)) return (AttachOutcome.AlreadyAttached, existing);
        var record = new AttachRecord(dispatcher, dispatcher.AttachPath);
        _attached.AddOrUpdate(dispatcher, record);
        return (dispatcher.IsProvider || dispatcher.IsCode ? AttachOutcome.Attached : AttachOutcome.RegisteredByHost, record);
    }

    private static object AttachKey(ActivityContext context)
    {
        if (context.GetExtension<ExtensionDispatchTrackingParticipant>() is { Declined: false } registered)
        {
            if (!registered.IsProvider || registered.ConfirmProvider(context.WorkflowInstanceId)) return registered;
            // A host exposed the provider but never gave it the correct instance. Silence
            // that participant before attempting the checked live hook.
            registered.Stop();
        }
        return LiveExecutionHook.GetHost(context);
    }
}

/// <summary>What <see cref="SuperExtensions.AttachCore"/> did.</summary>
internal enum AttachOutcome
{
    /// <summary>A dispatcher was attached to the workflow.</summary>
    Attached,

    /// <summary>An earlier call attached one already; nothing changed.</summary>
    AlreadyAttached,

    /// <summary>The host registered its own dispatcher (UseSuperExtensions); none was attached.</summary>
    RegisteredByHost,
}

/// <summary>A workflow instance that already has a dispatcher.</summary>
internal sealed class AttachRecord
{
    private int _repeatSeen;
    private int _captureWarned;

    public AttachRecord(ExtensionDispatchTrackingParticipant dispatcher, SuperAttachPath path)
    {
        Dispatcher = dispatcher;
        Path = path;
    }

    /// <summary>The workflow's dispatcher.</summary>
    public ExtensionDispatchTrackingParticipant Dispatcher { get; }

    public SuperAttachPath Path { get; }

    /// <summary>True only the first time it is called, so a Super Initialize in a loop logs its repeat once.</summary>
    public bool FirstRepeat() => Interlocked.Exchange(ref _repeatSeen, 1) == 0;

    /// <summary>True only the first time it is called, so a missing argument capture is reported once per run.</summary>
    public bool FirstCaptureWarning() => Interlocked.Exchange(ref _captureWarned, 1) == 0;

}
