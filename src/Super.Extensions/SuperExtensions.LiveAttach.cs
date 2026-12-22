using System.Activities;
using System.Runtime.CompilerServices;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    // Workflows that already have a dispatcher: keyed by the workflow instance (the CoreWF host) after a
    // successful attach, or by the host's own dispatcher when it registered one with UseSuperExtensions.
    // The keys are weak, so an entry never keeps a finished workflow alive, and a workflow that is unloaded
    // and loaded again (a new host, without the dispatcher) attaches again.
    private static readonly ConditionalWeakTable<object, AttachRecord> _attached = new();

    /// <summary>
    /// Attaches the extension dispatcher to the workflow that is currently executing, by reaching into
    /// the live CoreWF executor via reflection. Call this from inside a running activity (e.g. an
    /// "initialize" activity placed at the start of the workflow) when the host does not call
    /// <see cref="UseSuperExtensions(WorkflowApplication, Activity, bool)"/> itself — notably the UiPath
    /// Robot. This installs the observer only. Use <see cref="SuperInitialize"/> to discover
    /// project extensions. The dispatcher can only report records it receives and maps to activities.
    /// </summary>
    /// <remarks>
    /// A workflow instance gets one dispatcher. Once one is attached, calling this again in the same
    /// instance does nothing, and so does calling it in a workflow whose host registered the dispatcher
    /// with UseSuperExtensions: a second dispatcher would repeat every event. The dispatcher already in
    /// place keeps its own <paramref name="captureArguments"/> setting.
    /// </remarks>
    /// <exception cref="SuperAttachException">A CoreWF member the hook needs is missing or failed.</exception>
    public static void AttachToCurrentWorkflow(ActivityContext context, bool captureArguments = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        AttachCore(context, captureArguments, settings: null);
    }

    /// <summary>Attaches the dispatcher to the running workflow, unless it has one already.</summary>
    /// <param name="settings">This run's project settings, for the failure threshold; null means defaults.</param>
    /// <returns>What happened, and the record of the workflow's dispatcher.</returns>
    internal static (AttachOutcome Outcome, AttachRecord Record) AttachCore(ActivityContext context, bool captureArguments, IActivitiesSettingsReader? settings)
    {
        var key = AttachKey(context);
        if (_attached.TryGetValue(key, out var existing))
        {
            return (AttachOutcome.AlreadyAttached, existing);
        }

        if (key is ExtensionDispatchTrackingParticipant registered)
        {
            // The host registered its own dispatcher (UseSuperExtensions): a second one would repeat every event.
            var hostRecord = new AttachRecord(registered, hostRegistered: true);
            _attached.AddOrUpdate(key, hostRecord);
            return (AttachOutcome.RegisteredByHost, hostRecord);
        }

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
            // attach must deliver nothing. Nothing is recorded, so a later call tries again.
            participant.Stop();
            throw;
        }

        var record = new AttachRecord(participant, hostRegistered: false);
        _attached.AddOrUpdate(key, record);
        return (AttachOutcome.Attached, record);
    }

    /// <summary>
    /// What identifies the running workflow: the dispatcher its host registered, if any (no reflection
    /// needed), otherwise the CoreWF workflow instance.
    /// </summary>
    private static object AttachKey(ActivityContext context)
        => (object?)context.GetExtension<ExtensionDispatchTrackingParticipant>() ?? LiveExecutionHook.GetHost(context);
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
    private int _runSettingsApplied;

    public AttachRecord(ExtensionDispatchTrackingParticipant dispatcher, bool hostRegistered)
    {
        Dispatcher = dispatcher;
        HostRegistered = hostRegistered;
    }

    /// <summary>The workflow's dispatcher.</summary>
    public ExtensionDispatchTrackingParticipant Dispatcher { get; }

    /// <summary>Whether the host registered it (UseSuperExtensions) rather than an attach.</summary>
    public bool HostRegistered { get; }

    /// <summary>True only the first time it is called, so a Super Initialize in a loop logs its repeat once.</summary>
    public bool FirstRepeat() => Interlocked.Exchange(ref _repeatSeen, 1) == 0;

    /// <summary>True only the first time it is called, so a missing argument capture is reported once per run.</summary>
    public bool FirstCaptureWarning() => Interlocked.Exchange(ref _captureWarned, 1) == 0;

    /// <summary>True only the first time it is called, so the run's settings are applied to the dispatcher once.</summary>
    public bool FirstRunSettings() => Interlocked.Exchange(ref _runSettingsApplied, 1) == 0;
}
