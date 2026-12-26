using System.Activities;
using System.Activities.Tracking;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Candidate = Super.Extensions.ExtensionRegistry.Candidate;

namespace Super.Extensions;

/// <summary>
/// Observes delivered activity state records and dispatches before/after hooks to the registered
/// extensions that apply to each activity. Records carry only activity identity (the activity
/// definition reference is internal to the runtime), so we map <c>record.Activity.Id</c> back to the
/// <see cref="Activity"/> using a tree map built from <see cref="WorkflowInspectionServices"/>.
/// </summary>
/// <remarks>
/// No exception may leave <see cref="Track"/>. CoreWF aborts the workflow instance when an ordinary
/// exception escapes it (a Try Catch in the workflow cannot handle that abort), and hangs the run when
/// a fatal one does (see <see cref="ExceptionGuard"/>). So every call into an extension is guarded on its
/// own, failures are counted per extension in <see cref="Failures"/>, and an extension that keeps
/// failing, or throws a fatal exception, is disabled for the rest of the run.
/// </remarks>
internal sealed partial class ExtensionDispatchTrackingParticipant : TrackingParticipant
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyArguments =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>());

    private Activity? _root;
    private bool _captureArguments;
    private readonly Func<Activity, IEnumerable<Activity>> _getChildren;
    private readonly object _gate = new();
    internal readonly record struct Definition(Activity Activity, int Depth, string? ParentId)
    {
        // Code has no definition tree, so its activities get their ID here.
        internal string Id { get; init; } = Activity.Id;
        /// <summary>Level of the nearest enclosing Set Capture Level.</summary>
        internal ActivityTelemetryLevel CaptureLevel { get; init; }
    }
    private Dictionary<string, Definition>? _byId;
    private Dictionary<Activity, Candidate[]>? _matches;
    private RunContext? _run;
    private RunMetadata? _metadata;
    private IExecutorRuntime? _runtime;
    private IActivitiesSettingsReader? _settings;

    public ExtensionDispatchTrackingParticipant(Activity root, bool captureArguments,
        ExtensionRegistry? supplied = null, IActivitiesSettingsReader? settings = null)
        : this(root, captureArguments, new ExtensionFailureTracker(settings is RunConfiguration { Disabled: true }
            ? ExtensionFailureTracker.DefaultThreshold : SuperExtensionsSettings.ReadFailureThreshold(settings)), supplied: supplied)
    {
        HostSettings = settings is RunConfiguration configuration ? configuration.Project : settings;
        _settings = settings;
    }

    // A host can receive records before Super Initialize, or never execute it. In that case
    // the dispatcher has the workflow instance ID but no Robot job metadata yet.
    internal RunContext ContextFor(Guid instanceId)
    {
        if (Volatile.Read(ref _run) is { } current) return current;
        lock (_gate)
        {
            if (_run != null) return _run;
            _metadata ??= new();
            _metadata.Policy ??= Configuration?.Central.Rules?.Stamp;
            if (!IsCode) _metadata.Trace.Identify(null, instanceId);
            return _run = new RunContext(instanceId, _metadata, Policy.Redaction);
        }
    }

    internal static ExtensionDispatchTrackingParticipant ForHost(Activity root, bool captureArguments,
        ExtensionRegistry registry, IActivitiesSettingsReader? projectSettings)
    {
        // A host may never run Super Initialize. Apply process and machine controls before
        // the first callback, independently for each invocation of a reused definition.
        var state = new RunConfigurationState { HostOnly = true, HostDefaults = projectSettings };
        var settings = state.Current = new RunConfiguration(projectSettings, state: state);
        using var scope = new RuntimeScope(null, settings);
        var selected = settings.Disabled ? ExtensionRegistry.ForHost([]) :
            settings.HasExclusions ? ExtensionRegistry.ForHost(registry.Where(e =>
                !settings.Excludes(ExtensionDiscovery.ImplementationType(e)))) : registry;
        var dispatcher = new ExtensionDispatchTrackingParticipant(root, captureArguments, selected, settings)
            { HostConfiguration = state };
        if (!settings.Disabled) settings.Health.Observe(dispatcher);
        // Even AppliesTo and lifecycle callbacks must wait for a valid capture policy.
        // Keep the host instances so an initializer can correct a missing binding.
        if (!settings.Disabled && !settings.Failed) _ = dispatcher.Policy;
        if (settings.Failed || settings.Central.Blocks) dispatcher.Suspend();
        return dispatcher;
    }

    internal IActivitiesSettingsReader? HostSettings { get; }
    internal RunConfigurationState? HostConfiguration { get; private init; }
    internal RunConfiguration? Configuration => _settings as RunConfiguration;
    internal ExtensionRegistry Extensions { get; private set; } = SuperExtensions.Defaults;
    internal bool Initialized { get; private set; }
    internal string? ActivePolicyId => _policy?.Redaction.Id;
    internal ActivityVolumeStatistics VolumeSnapshot() => _run?.Volume.Snapshot() ?? new();

    // A listener can retain the public context past a policy change or
    // workflow completion. End the old binding before replacing its registry.
    private void RetireBinding()
    {
        if (_run is not { } previous) return;
        foreach (var extension in Extensions)
        {
            if (extension is not IBindingCleanup cleanup) continue;
            try { cleanup.Release(previous); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                RunHealth.Warn("SUPER-D014", "Could not release a workflow binding.");
            }
        }
    }

    private void ReplaceContext(RunContext replacement)
    {
        RetireBinding();
        Volatile.Write(ref _run, replacement);
    }

    internal void ApplyConfiguration(RunConfiguration settings, CapturePolicy policy, int threshold)
    {
        settings.EnsureValid();
        lock (_gate)
        {
            if (!ReferenceEquals(_settings, settings))
            {
                // A late lookup can fail without suspending the dispatcher. Retire
                // its cached header while the failed binding still blocks delivery.
                EndProvenance();
                if (_metadata != null) _metadata.Policy = settings.Central.Rules?.Stamp;
                if (_run is { } current && _metadata is { } source)
                    ReplaceContext(new RunContext(current.WorkflowInstanceId, source,
                        policy.Redaction));
                ForgetPendingMessages();
                DiscardVolume();
            }
            _runtime = settings.Runtime;
            _settings = settings;
            Policy = policy;
        }
        Failures.Threshold = threshold;
        BindSummary();
        _secretSteps = null;
        _matches = null;
        _suspended = settings.Central.Blocks;
    }

    private bool Skip(IActivityExtension extension) =>
        Failures.IsDisabled(extension) || Configuration is { } config &&
        (config.Failed || config.HasExclusions && config.IsDisabled(ExtensionDiscovery.ImplementationType(extension)));

    // A successful retry keeps live senders. Ask those in the accepted registry
    // for their actual routes instead of rebuilding them from new settings.
    internal void RegisterConnectivity(RunConfiguration run, Action<string, OutboundHttp, Uri> include)
    {
        if (!Ready || run.Disabled || run.Failed) return;
        foreach (var extension in Extensions)
        {
            var instance = ExtensionDiscovery.Unwrap(extension);
            if (instance is not (ISinkExtension or IConnectivitySource) || Skip(extension)) continue;
            var registration = new OutboundHttp.Registration();
            using var scope = new RuntimeScope(run.Runtime, run, registration: registration);
            try
            {
                string? only = null;
                if (instance is IConnectivitySource source) source.RegisterConnectivity(run);
                else if (instance is ISinkExtension { SinkName: { } name } sink && SinkOptions.ValidName(name))
                {
                    only = name;
                    sink.RegisterConnectivity(run);
                }
                foreach (var route in registration.Destinations)
                    if (only == null || route.Name == only) include(route.Name, route.Transport, route.Endpoint);
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                RunHealth.Warn("SUPER-D014", "Could not register a connectivity check.");
            }
        }
    }

    internal void Initialize(ExtensionRegistry extensions, Guid instanceId, JobInformation job,
        IExecutorRuntime? runtime, IActivitiesSettingsReader? settings, RunLabels labels = default,
        TraceContext? caller = null, bool useJobKey = true, SavedSegment? earlier = null)
    {
        if (Initialized) throw new InvalidOperationException("The workflow's extension registry is sealed.");
        lock (_gate)
        {
            _metadata ??= new();
            _metadata.Job = job;
            _metadata.Labels = labels;
            _metadata.Policy = (settings as RunConfiguration)?.Central.Rules?.Stamp;
            if (earlier != null) _metadata.Trace.Resume(earlier);
            _metadata.Trace.Bind(caller, useJobKey ? job.JobId : null);
            // Several coded runs of a job can name the same workflow instance.
            if (!IsCode) _metadata.Trace.Identify(job.JobId, instanceId);
            if (!ReferenceEquals(_settings, settings))
            {
                ForgetPendingMessages();
                DiscardVolume();
            }
            ReplaceContext(new RunContext(instanceId, _metadata,
                ValueRedaction.FromSettings(settings)));
        }
        _runtime = runtime;
        _settings = settings;
        Subscribe(extensions);
        Extensions = extensions;
        _secretSteps = null;
        _matches = null; // Earlier host records may have used a different registry and settings.
        _suspended = false;
        Initialized = true;
    }

    /// <param name="root">The root activity of the workflow being tracked.</param>
    /// <param name="captureArguments">Whether to read live arguments for applicable activities.</param>
    /// <param name="failures">Failure accounting for this run.</param>
    /// <param name="getChildren">Child enumeration for the activity map; tests replace it to inject failures.</param>
    /// <param name="supplied">The host registry, if already available.</param>
    internal ExtensionDispatchTrackingParticipant(
        Activity root,
        bool captureArguments,
        ExtensionFailureTracker failures,
        Func<Activity, IEnumerable<Activity>>? getChildren = null, ExtensionRegistry? supplied = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _captureArguments = captureArguments;
        Failures = failures ?? throw new ArgumentNullException(nameof(failures));
        _getChildren = getChildren ?? WorkflowInspectionServices.GetActivities;
        Extensions = supplied ?? SuperExtensions.Defaults;
        Subscribe(Extensions);
    }

    /// <summary>Failure counts and circuit-breaker state for this run.</summary>
    internal ExtensionFailureTracker Failures { get; }
    internal ActivityTimings Timings { get; } = new();

    /// <summary>Whether this dispatcher may read argument values from the records.</summary>
    internal bool CapturesArguments => _captureArguments;

    private CapturePolicy? _policy;

    /// <summary>
    /// Which captured values reach extensions, and the redaction rules they get. Until a run's Super Initialize
    /// sets its own, the host-provided project settings apply, with <c>project.json</c> from
    /// <see cref="CapturePolicy.SelfHostedProjectDirectory"/>.
    /// </summary>
    internal CapturePolicy Policy
    {
        get => Volatile.Read(ref _policy) ?? CreateDefaultPolicy();
        set => Volatile.Write(ref _policy, value ?? throw new ArgumentNullException(nameof(value)));
    }

    private CapturePolicy CreateDefaultPolicy()
    {
        var created = CapturePolicy.Create(_settings, CapturePolicy.SelfHostedProjectDirectory());
        return Interlocked.CompareExchange(ref _policy, created, null) ?? created;
    }

    private volatile bool _stopped;
    private volatile bool _suspended;

    // Pause existing host listeners after a failed configuration. An explicit retry
    // can still bind the same provider. Never replay data from the failed interval.
    internal void Suspend()
    {
        _suspended = true;
        EndProvenance();
        DiscardVolume();
        LostStates += _early?.Count(static item => item.Record is ActivityStateRecord) ?? 0;
        _early = null;
    }

    /// <summary>
    /// Makes the participant ignore every record from now on. Used when the attach fails after the
    /// participant may already sit in a tracking provider, so a failed attach delivers nothing.
    /// </summary>
    internal void Stop()
    {
        _stopped = true;
        EndProvenance();
        DiscardVolume();
        _early = null;
    }

    protected override void Track(TrackingRecord record, TimeSpan timeout)
    {
        // Records that wait for a binding are replayed later, outside any save.
        _hostTimeout = timeout;
        try { TrackSafely(record, record.EventTime); }
        finally { _hostTimeout = TimeSpan.Zero; }
    }

    private void TrackSafely(object record, DateTime time)
    {
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        try
        {
            // A paused dispatcher still owns its extensions. Let the persistence
            // participant release them only after a successful unload or commit.
            if (record is WorkflowInstanceRecord instance && _persistence != null)
                _persistence.Unloading = instance.State == WorkflowInstanceStates.Unloaded;
            if (_stopped || _suspended || Configuration?.Failed == true)
            {
                _paused = true;
                DiscardVolume();
                Timings.LoseStarts();
                if (record is ActivityStateRecord) LostStates++;
                // Disposal runs extension code and needs the same containment as callbacks.
                if (record is WorkflowInstanceRecord { State: WorkflowInstanceStates.Aborted or
                    WorkflowInstanceStates.Completed or WorkflowInstanceStates.Canceled or WorkflowInstanceStates.Terminated })
                    Dispose();
                return;
            }
            if (!Ready && record is TrackingRecord early)
            {
                if (Declined) return;
                Buffer(early);
                if (_automatic != AutomaticAttach.Never && early is ActivityStateRecord { State: ActivityStates.Executing } state &&
                    state.Activity.Id == _root?.Id) StartAutomatic(state);
                return;
            }
            DrainProvenance();
            Deliver(record, time);
            WarnAboutSecrets();
        }
        catch (Exception ex)
        {
            // Last line of defence: the per-call guards below should already have contained it.
            try
            {
                Failures.RecordDispatcherFailure(nameof(Track), ex);
            }
            catch
            {
                // Reporting must not turn a contained failure into an abort or a hang.
            }
        }
    }

    private void Dispatch(ActivityStateRecord asr, DateTime time)
    {
        if (asr.State == ActivityStates.Faulted) KeepVolume();
        _dispatching = asr;
        var key = asr.Activity.InstanceId;
        var position = _positions?.GetValueOrDefault(key);
        if (asr.State is ActivityStates.Closed or ActivityStates.Canceled or ActivityStates.Faulted)
        {
            _positions?.Remove(key);
            // A Try Catch whose Catch throws another exception ends Canceled or Faulted.
            SettleFault(key, asr.RecordNumber, time);
        }
        var map = EnsureMap();
        bool started = asr.State == ActivityStates.Executing;
        if (!map.TryGetValue(asr.Activity.Id, out var definition))
        {
            if (!started)
            {
                _spans?.Forget(key);
                ApplyLink(key, null);
            }
            Configuration?.Health.Unmapped();
            // A host can track a part of the workflow on purpose. Otherwise the map has a gap.
            if (SeesWholeWorkflow) LostStates++;
            return;
        }

        var (activity, depth, _) = definition;
        _definitionDepth = depth;
        _definitionActivity = activity;
        RememberSecrets(asr, activity);
        // A late attachment, a reload or a tracked subtree never sees the workflow's own root start.
        if (started && ReferenceEquals(activity, Instance?.WorkflowDefinition)) Timings.Begin();
        bool neverRan = Timings.NeverRan(key, asr.State);
        var duration = Timings.Observe(key, asr.State, time);
        IReadOnlyDictionary<string, object?>? arguments = null;
        int capturedWith = 0;
        CapturePolicy? policy = null;
        ActivitySettings? settings = null;
        string? safeName = null;
        // An extension can learn a credential while it handles this record. The span then has to check its text again.
        int secrets = started || _spans == null ? 0 : SecretCount;

        // Filter this record's text once, for the first listener that needs it.
        void Prepare(bool capture)
        {
            policy ??= Policy;
            settings ??= policy.Rules.For(activity, definition.CaptureLevel).SafeFor(policy.Redaction);
            // An earlier observer may have resolved a credential since
            // this record's values were filtered. Never reuse clipped text.
            if (capture && arguments == null)
            {
                if (ProtectingRecords) capturedWith = Configuration?.SensitiveValueCount ?? 0;
                arguments = ReadArguments(asr, activity, policy, settings);
            }
            if (ProtectingRecords && capturedWith != (Configuration?.SensitiveValueCount ?? 0))
            {
                arguments = EmptyArguments;
                safeName = null;
            }
            safeName ??= policy.Redaction.Redact(asr.Activity.Name) ?? ValueRedaction.RedactedValue;
        }

        // Tracking is serial per dispatcher. Refine matches on the first observation of each
        // definition, preserving the order of filter calls and callbacks. Repeated instances
        // of a loop body share the definition. Other invocations have their own cache.
        var candidates = _matches?.GetValueOrDefault(activity) ?? Extensions.Candidates;
        Candidate[]? revised = null;
        bool excluded = false;
        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            var ext = candidate.Extension;
            if (Skip(ext))
            {
                continue;
            }

            string callback = nameof(IActivityExtension.AppliesTo);
            try
            {
                // A failed check stays unresolved and is retried unless the breaker opens.
                if (candidate.Match == null)
                {
                    bool applies = ext.AppliesTo(activity);
                    Failures.RecordSuccess(ext, callback);
                    if (ext is IStaticActivityFilter)
                    {
                        revised ??= candidates.ToArray();
                        revised[i] = candidate with { Match = applies };
                        excluded |= !applies;
                    }
                    if (!applies || Configuration?.Failed == true) continue;
                }

                Prepare(capture: true);
                var ctx = new ExtensionExecutionContext(asr.Activity, asr.State, ContextFor(asr.InstanceId), activity, ext,
                    arguments!, policy!.Redaction, isRoot: ReferenceEquals(activity, _root), settings: settings,
                    position: position,
                    eventTime: time, recordNumber: asr.RecordNumber, duration: duration, safeName: safeName,
                    neverRan: neverRan);
                if (started)
                {
                    callback = nameof(IActivityExtension.OnActivityStarted);
                    ext.OnActivityStarted(ctx);
                }
                else
                {
                    callback = nameof(IActivityExtension.OnActivityClosed);
                    using var terminal = new RuntimeScope(this, ctx);
                    ext.OnActivityClosed(ctx);
                }

                Failures.RecordSuccess(ext, callback);
            }
            catch (Exception ex)
            {
                Failures.RecordFailure(ext, callback, safeName ?? ValueRedaction.RedactedValue, ex);
            }
        }

        SpanTree.Node? node = null;
        if (_spans != null)
        {
            try
            {
                if (started) _spans.Observe(asr.Activity, time);
                else
                {
                    Prepare(capture: _spanArguments);
                    // Another extension can have captured them. They would only count towards the volume limits.
                    node = EndSpan(asr, time, definition, duration, neverRan, settings!, safeName!, _spanArguments ? arguments : null, secrets);
                }
            }
            catch (Exception ex) { Failures.RecordDispatcherFailure("span tree", ex); }
        }

        // After its span, because only now it is known whether the volume policy keeps that one.
        if (_logSinks.Length > 0 && asr.State == ActivityStates.Closed && !neverRan && asr.Activity.TypeName == LogMessage)
        {
            try
            {
                Prepare(capture: false);
                SendLog(asr, time, activity, settings!, safeName!, node);
            }
            catch (Exception ex) { Failures.RecordDispatcherFailure("log message", ex); }
        }

        _group = null;
        _filtered = false;

        if (revised != null)
        {
            _matches ??= new(ReferenceEqualityComparer.Instance);
            _matches[activity] = excluded ? Array.FindAll(revised, static item => item.Match != false) : revised;
        }

        // A host can track a subtree with several live instances. Observe removes just the
        // matching start. Only the workflow root or dispatcher disposal ends the whole run.
        // A workflow outcome and even the root's fault can follow its terminal activity record.
        if (ReferenceEquals(activity, Instance?.WorkflowDefinition ?? _root) &&
            asr.State is ActivityStates.Closed or ActivityStates.Faulted or ActivityStates.Canceled)
        {
            Timings.Clear();
            EndProvenance();
            if (_tail == null && _flushes == null && _spans == null && _summarizer == null && _usage == null && _metricSinks.Length == 0 && _logSinks.Length == 0 &&
                !Has(WorkflowEvents.Lifecycle | WorkflowEvents.Faults))
                Extensions.ReleaseOwned();
        }
    }

    /// <summary>
    /// The record's argument values that may reach extensions under <paramref name="policy"/>: inputs only, none
    /// for an excluded or private activity, no sensitive names, and sensitive types as their marker.
    /// </summary>
    private IReadOnlyDictionary<string, object?> ReadArguments(ActivityStateRecord asr, Activity activity, CapturePolicy policy,
        ActivitySettings settings)
    {
        if (!_captureArguments || IsCode || SuppressesCapture(activity))
        {
            return EmptyArguments;
        }

        try
        {
            // An explicit query with no argument names gets an empty dictionary. The public
            // constructor preserves the live ActivityInfo and computes values on first read.
            // Replayed identities never enter this path. Variables are never requested.
            var live = new ActivityStateRecord(asr.InstanceId, asr.RecordNumber, asr.Activity, asr.State);
            return policy.Filter(activity, live.Arguments, ProtectingRecords, settings, _fingerprints);
        }
        catch (Exception ex)
        {
            Failures.RecordDispatcherFailure("argument capture", ex);
            return EmptyArguments;
        }
    }

    // A terminal source can arrive after outer cleanup. Companions must apply
    // the same activity rules as dispatch before repeating a fault identity.
    internal Activity? FaultDefinition(string id)
    {
        if (!EnsureMap().TryGetValue(id, out var source)) return null;
        return SettingsFor(source).ShouldEmit(ActivityStates.Faulted) ? source.Activity : null;
    }

    private ActivitySettings SettingsFor(in Definition item) => Policy.Rules.For(item.Activity, item.CaptureLevel);

    private Dictionary<string, Definition> EnsureMap()
    {
        if (_byId is not null)
        {
            return _byId;
        }

        lock (_gate)
        {
            if (_byId is null)
            {
                var map = new Dictionary<string, Definition>(StringComparer.Ordinal);
                if (_root != null) BuildMap(_root, map, new HashSet<Activity>());
                _byId = map;
            }
        }
        return _byId;
    }

    // Both expressions and scheduled children have independent tracking records.
    // The map can predate Super Initialize, so check owners against the active policy.
    private Dictionary<Activity, Activity>? _captureParents;

    private bool SuppressesCapture(Activity activity)
    {
        return activity is ISuppressArgumentCapture || InExcludedContainer(activity);
    }

    private bool InExcludedContainer(Activity activity)
    {
        while (_captureParents != null && _captureParents.TryGetValue(activity, out var owner))
        {
            if (owner is IOpenBody scope && scope.IsBody(activity) ? Policy.HidesText(owner) : Policy.Excludes(owner)) return true;
            activity = owner;
        }
        return false;
    }

    private void BuildMap(Activity activity, Dictionary<string, Definition> map, HashSet<Activity> visited,
        Activity? captureParent = null, int depth = 0, string? parentId = null,
        ActivityTelemetryLevel level = ActivityTelemetryLevel.Inherit)
    {
        if (activity is null || !visited.Add(activity))
        {
            return;
        }

        if (captureParent != null)
            (_captureParents ??= new(ReferenceEqualityComparer.Instance)).Add(activity, captureParent);
        if (!string.IsNullOrEmpty(activity.Id))
        {
            map[activity.Id] = new(activity, depth, parentId) { CaptureLevel = level };
            // These need the exact parent and the exception that leaves their span.
            if (activity is LinkTraceFromItem or ISpanStep or ISpanScope) _forSpans = WorkflowEvents.Hierarchy | WorkflowEvents.Faults;
            // Only the activities a scope schedules enter it. Its own argument
            // expressions, like the scope activity itself, belong to the outer scope.
            if (activity is SuperScope scope)
                foreach (var child in scope.Activities)
                    if (!string.IsNullOrEmpty(child.Id))
                        (_scopeChildren ??= new(StringComparer.Ordinal)).Add(child.Id);
        }

        List<Activity> children;
        try
        {
            children = _getChildren(activity).ToList();
        }
        catch (Exception ex)
        {
            // Skip this subtree only: activities mapped elsewhere still dispatch, and the map is built
            // once, so the failure is not repeated on every record.
            Failures.RecordDispatcherFailure($"activity map ('{Policy.Redaction.Redact(activity.DisplayName)}')", ex);
            return;
        }

        // The scope itself keeps the level around it.
        if (activity is ICaptureLevelScope { Level: not ActivityTelemetryLevel.Inherit } capture) level = capture.Level;
        foreach (var child in children)
            BuildMap(child, map, visited, activity, depth + 1, activity.Id, level);
    }
}
