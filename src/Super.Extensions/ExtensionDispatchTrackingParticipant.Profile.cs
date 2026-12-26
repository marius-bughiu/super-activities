using System.Activities.Tracking;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

// An extension that keeps argument values outside the shared sink queue needs credentials
// filtered out before the values are formatted and clipped.
internal interface IProtectedRecordConsumer
{
    bool ProtectRecords { get; }
    /// <summary>Whether it also needs keyed hashes of the original inputs.</summary>
    bool FingerprintInputs => false;
}

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private readonly List<(IWorkflowEventExtension Listener, WorkflowEvents Kinds)> _listeners = new();
    private WorkflowEvents _subscribed;
    private WorkflowEvents _requested;
    // Link Trace From Item and custom spans need the exact container and the faults that leave it, whatever the workflow selects.
    private WorkflowEvents _forSpans;
    internal bool CapturingFailures { get; private set; }
    internal bool ProtectingRecords { get; private set; }
    private bool _fingerprints;

    public override TrackingProfile TrackingProfile
    {
        get
        {
            // CoreWF reads this once, typically at root entry, before a project can be discovered.
            // A late mutation cannot change the runtime's already compiled filter.
            if (base.TrackingProfile == null)
            {
                _requested = _subscribed;
                if (!Initialized && Instance != null && IsProvider && !HasInitializer()) _requested |= PrepareAutomatic();
                else if (!Initialized && Instance != null)
                {
                    // CoreWF keeps just one provider per concrete type. Read the union from
                    // the validated definition so a repeated initializer cannot erase a selection.
                    foreach (var (activity, _, _) in EnsureMap().Values)
                        if (activity is SuperInitialize init)
                            _requested |= init.AdditionalEvents & WorkflowEvents.All;
                }
                // A late attachment has no WorkflowInstanceProxy. Its root is already validated.
                else if (_root?.Id is { Length: > 0 }) _ = EnsureMap();

                // Internal scope and queue item tracking does not opt other listeners into these events.
                base.TrackingProfile = Declined ? new() { Name = "Super.Workflow.v3.none" } : BuildProfile(_requested | _forSpans |
                    (_scopeChildren == null ? WorkflowEvents.None : WorkflowEvents.Hierarchy));
            }
            return base.TrackingProfile;
        }
        set => base.TrackingProfile = value;
    }

    internal void Subscribe(ExtensionRegistry registry)
    {
        CapturingFailures = registry.Any(extension =>
            extension is IFaultEvidenceConsumer { FaultDetails: not null });
        ProtectingRecords = CapturingFailures || registry.Any(extension =>
            extension is IProtectedRecordConsumer { ProtectRecords: true });
        _fingerprints = registry.Any(extension => extension is IProtectedRecordConsumer { FingerprintInputs: true });
        SubscribeSpans(registry);
        SubscribeMetrics(registry);
        SubscribeLogs(registry);
        SelectSummary(registry);
        _usage = registry.OfType<IAiUsageSource>().FirstOrDefault();
        // A newly discovered observer can precede a host listener. Rebuild in registry
        // order without re-reading user subscription getters during initialization.
        Dictionary<IWorkflowEventExtension, WorkflowEvents>? previous = null;
        if (_listeners.Count != 0)
        {
            previous = new(ReferenceEqualityComparer.Instance);
            foreach (var (extension, events) in _listeners) previous.Add(extension, events);
            _listeners.Clear();
            _subscribed = WorkflowEvents.None;
        }
        foreach (var extension in registry)
        {
            if (extension is not IWorkflowEventExtension listener) continue;
            // The summary follows the settings of the run, which a host instance only gets now.
            if (listener is not IRunSummarySource && previous != null && previous.TryGetValue(listener, out var existing))
            {
                _listeners.Add((listener, existing));
                _subscribed |= existing;
                continue;
            }
            var kinds = Subscription(listener);
            _listeners.Add((listener, kinds));
            _subscribed |= kinds;
        }
    }

    /// <summary>What the extension asks for, without the events that a running workflow does not collect.</summary>
    private WorkflowEvents Subscription(IWorkflowEventExtension listener)
    {
        var kinds = WorkflowEvents.None;
        try { kinds = listener.Subscriptions & WorkflowEvents.All; }
        catch (Exception ex)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            RunHealth.Warn("SUPER-D010", $"Cannot read workflow event subscriptions for {ExtensionDiscovery.ImplementationType(listener).FullName}. " +
                "Optional events are disabled for this extension.", TraceEventType.Warning);
        }
        var collected = listener is ISpanSink or IRunSummarySource ? _requested | _forSpans : _requested;
        var missing = kinds & ~collected;
        if (base.TrackingProfile == null || missing == WorkflowEvents.None) return kinds;
        // The summary is on by default and says itself that it has no exception types.
        if (listener is not IRunSummarySource)
            RunHealth.Warn("SUPER-D010", $"The workflow profile lacks {missing} for {ExtensionDiscovery.ImplementationType(listener).FullName}. " +
                (IsProvider ? "Select these additional events on Super Initialize." :
                    "Register the extension with UseSuperExtensions before execution."), TraceEventType.Warning);
        return kinds & collected;
    }

    private static TrackingProfile BuildProfile(WorkflowEvents kinds)
    {
        // A definition can be reused with different hosts. CoreWF caches by profile name and
        // definition ID, ignoring query contents. Keep the names distinct and bounded.
        var profile = new TrackingProfile
        {
            Name = $"Super.Workflow.v3.{(int)kinds}",
            ImplementationVisibility = ImplementationVisibility.All
        };
        profile.Queries.Add(new ActivityStateQuery { ActivityName = "*", States = { "*" } });

        // A host can observe a subtree and never see the root in its activity map.
        // Always collect the workflow outcome for disposal, even without public callbacks.
        // Only the unhandled exception state separates a faulted run from an explicit termination.
        var instance = new WorkflowInstanceQuery
        {
            States =
            {
                WorkflowInstanceStates.Persisted, WorkflowInstanceStates.Unloaded,
                WorkflowInstanceStates.Completed, WorkflowInstanceStates.Terminated,
                WorkflowInstanceStates.Canceled, WorkflowInstanceStates.Aborted,
                WorkflowInstanceStates.UnhandledException
            }
        };
        if ((kinds & WorkflowEvents.Lifecycle) != 0)
        {
            instance.States.Add(WorkflowInstanceStates.Started);
            instance.States.Add(WorkflowInstanceStates.Resumed);
        }
        profile.Queries.Add(instance);
        if ((kinds & WorkflowEvents.Hierarchy) != 0) profile.Queries.Add(new ActivityScheduledQuery());
        if ((kinds & WorkflowEvents.Faults) != 0) profile.Queries.Add(new FaultPropagationQuery());
        if ((kinds & WorkflowEvents.Cancellation) != 0) profile.Queries.Add(new CancelRequestedQuery());
        if ((kinds & WorkflowEvents.Bookmarks) != 0) profile.Queries.Add(new BookmarkResumptionQuery { Name = "*" });
        return profile;
    }
}
