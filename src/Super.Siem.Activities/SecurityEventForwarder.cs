using System.Activities;
using System.Runtime.CompilerServices;
using Super.Extensions;
using Super.Siem.Activities;

[assembly: SuperExtension(typeof(SecurityEventForwarder))]

namespace Super.Siem.Activities;

/// <summary>Records classified workflow actions and the run's outcome. Off until the machine's operator enables it.</summary>
public sealed class SecurityEventForwarder : IWorkflowEventExtension, IStaticActivityFilter,
    IBindingCleanup, IFaultTypeListener, IProtectedRecordConsumer, ISecurityRecordSink, IConnectivitySource
{
    private readonly SecuritySettings _settings;
    // One host-supplied extension can serve several jobs. Never share a queue or a file between them.
    private readonly ConditionalWeakTable<RunContext, Session> _sessions = new();

    /// <summary>Read the operator's settings for the current run.</summary>
    public SecurityEventForwarder() : this(SecuritySettings.Read(SuperExtensions.CurrentSettings)) { }

    internal SecurityEventForwarder(SecuritySettings settings) => _settings = settings;

    /// <inheritdoc />
    public string Name => "SecurityEventForwarder";

    /// <inheritdoc />
    public bool CapturesArguments => _settings.CaptureInputs;

    bool IProtectedRecordConsumer.ProtectRecords => _settings.CaptureInputs;

    /// <inheritdoc />
    public WorkflowEvents Subscriptions => _settings.Enabled
        ? WorkflowEvents.Lifecycle | WorkflowEvents.Faults : WorkflowEvents.None;

    /// <inheritdoc />
    public bool AppliesTo(Activity activity) => _settings.Enabled && SecurityActivityTracker.Applies(_settings.Map, activity);

    /// <inheritdoc />
    public void OnActivityStarted(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is { } owner && SecurityActivityTracker.Kind(owner, _settings.Map, context) is { } kind)
            For(owner, context.Run).Actions.Started(context, kind);
    }

    /// <inheritdoc />
    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (RuntimeScope.Dispatcher is not { } owner) return;
        if (_sessions.TryGetValue(context.Run, out var session)) session.Actions.Ended(context);
        // The runtime also ends activities that it scheduled and never ran. They did nothing to record.
        if (context.NeverRan || SecurityActivityTracker.Kind(owner, _settings.Map, context) is not { } kind) return;
        For(owner, context.Run).Actions.Action(context, kind);
    }

    void IFaultTypeListener.OnFaultPropagated(FaultPropagatedEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner)
            For(owner, context.Run).Actions.Settle(context.InstanceId, context.ExceptionType);
    }

    /// <inheritdoc />
    public void OnActivityFaulted(ActivityFaultEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner) For(owner, context.Run).Actions.Faulted(context);
    }

    /// <inheritdoc />
    public void OnRunStarted(WorkflowEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner)
            For(owner, context.Run).Offer(new(owner, context.Run, context.EventTime, "run.started", "Started"));
    }

    /// <inheritdoc />
    public void OnRunCompleted(RunCompletedEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner) For(owner, context.Run).Actions.Completed(context);
    }

    bool ISecurityRecordSink.Enabled => _settings.Enabled;

    // The dispatcher gives the records about AI and the policy to the other extensions itself, so this must not publish them again.
    bool ISecurityRecordSink.TryOffer(RunContext run, SecurityRecord record) =>
        RuntimeScope.Dispatcher is { } owner && For(owner, run).Offer(record, publish: !SecurityRecord.IsOfferedToAll(record.Kind));

    void IConnectivitySource.RegisterConnectivity(RunConfiguration settings)
    {
        foreach (var destination in _settings.Destinations)
            if (destination.Route is { } route) route.Transport.RegisterSink(settings, route.Name, route.Endpoint);
    }

    // A destination that this machine cannot use has nothing to open.
    bool ISecurityRecordSink.IsActive(ExtensionDispatchTrackingParticipant owner) => _settings.Enabled &&
        (_settings.RegisteredSinks && owner.HasRecordSink || _settings.Destinations.Any(destination => destination.Open != null));

    void IBindingCleanup.Release(RunContext binding)
    {
        if (!_sessions.TryGetValue(binding, out var session)) return;
        _sessions.Remove(binding);
        session.Dispose();
    }

    // Without lifecycle events and on an unload there is no completion event.
    void IBindingCleanup.Finish(RunContext binding)
    {
        if (_sessions.TryGetValue(binding, out var session)) session.Actions.Settle();
    }

    /// <summary>
    /// Record a business event at every destination, or only in Splunk if a target is given. The audit trail keeps
    /// the events for every destination too, also while the forwarder is off.
    /// </summary>
    internal static bool Send(ActivityContext context, string? name, Dictionary<string, object?> properties, SplunkTarget? splunk = null)
    {
        if (SuperExtensions.TryDispatcherFor(context) is not { KeepsSecurityRecords: true } owner) return false;
        var sender = In(owner);
        if (splunk != null && sender == null) return false;
        return Report(owner, context, "business", (run, record) =>
        {
            var allowed = sender?._settings.Properties ?? SecuritySettings.BusinessProperties(owner.Configuration);
            string problem;
            if (!SecurityRecord.ValidName(name))
                problem = $"Send {(splunk == null ? "Security" : "Splunk")} Event needs a short fixed event name, such as AccessApproved.";
            else if (splunk?.IsValid == false)
                problem = "Send Splunk Event needs a valid index and source type or none.";
            else if (Rejected() is { } input)
                problem = $"The {input} repeats a credential or matches the redaction policy.";
            else return splunk == null ? owner.OfferSecurityRecord(run, record) : sender!.For(owner, run).OfferSplunk(record, splunk);
            RunHealth.Warn("SUPER-D014", problem + " No event was sent.");
            return false;

            // Says which one, because its text must not be in the log.
            string? Rejected() => !record.Business(name, properties, allowed) ? "name of a security event"
                : splunk is { Index: { } index } && !record.Allows(index) ? "index for Send Splunk Event"
                : splunk is { SourceType: { } type } && !record.Allows(type) ? "source type for Send Splunk Event" : null;
        });
    }

    internal static bool Test(ActivityContext context) =>
        SuperExtensions.TryDispatcherFor(context) is { Ready: true } owner && In(owner) is { } sender &&
        Report(owner, context, "test", (run, record) => sender.For(owner, run).Deliver(record));

    /// <summary>The forwarder of a run, if the operator turned it on.</summary>
    private static SecurityEventForwarder? In(ExtensionDispatchTrackingParticipant owner) =>
        owner.Configuration?.IsDisabled(typeof(SecurityEventForwarder)) == true ? null :
            owner.Extensions.OfType<SecurityEventForwarder>().FirstOrDefault(
                extension => extension._settings.Enabled && !owner.Failures.IsDisabled(extension));

    private static bool Report(ExtensionDispatchTrackingParticipant owner, ActivityContext context, string kind,
        Func<RunContext, SecurityRecord, bool> send)
    {
        using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        try
        {
            var run = owner.ContextFor(context.WorkflowInstanceId);
            return send(run, new(owner, run, DateTime.UtcNow, kind, "Reported"));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not prepare a security event.");
            return false;
        }
    }

    private Session For(ExtensionDispatchTrackingParticipant owner, RunContext run) =>
        _sessions.GetValue(run, _ => new Session(owner, _settings));

    // The destinations of one run. A further destination is one more entry in the settings.
    private sealed class Session(ExtensionDispatchTrackingParticipant owner, SecuritySettings settings) : IDisposable
    {
        private readonly (SecurityDestination Settings, SinkPipeline? Pipeline)[] _destinations = Open(settings.Destinations);
        internal SecurityActivityTracker Actions => _actions ??= new(owner, settings.Map, settings.CaptureInputs,
            fingerprints: false, record => Offer(record));
        private SecurityActivityTracker? _actions;

        private static (SecurityDestination, SinkPipeline?)[] Open(IEnumerable<SecurityDestination> destinations)
        {
            // The setting for the end of a run is one limit for all of them.
            var budget = new object();
            return destinations.Select(destination =>
            {
                var pipeline = destination.Open?.Invoke();
                if (pipeline != null) pipeline.Budget = budget;
                return (destination, pipeline);
            }).ToArray();
        }

        // Explicit admission skips latency sampling. The run's activity filters were applied before,
        // and its redaction policy to each text of the record. A project's rules for whole events must
        // not withhold the record from the operator's own destinations.
        internal bool Offer(SecurityRecord record, bool publish = true)
        {
            if (Finish(record) is not { } item) return false;
            publish &= settings.RegisteredSinks;
            bool wanted = publish, accepted = false;
            foreach (var pipeline in Takers(record))
            {
                wanted |= pipeline != null;
                accepted |= pipeline?.TryEnqueuePrepared(item) == true;
            }
            if (publish) accepted |= owner.TryPublishRecord(item);
            Trace(record, item);
            // A destination that is missing or takes only runs is the operator's choice, not a failure.
            if (wanted && !accepted) RunHealth.Warn("SUPER-D008", "No destination accepted a security event.");
            return accepted;
        }

        /// <summary>Offer a business event to Splunk alone.</summary>
        internal bool OfferSplunk(SecurityRecord record, SplunkTarget target)
        {
            if (_destinations.FirstOrDefault(destination => destination.Settings.Route?.Name == SplunkSink.Name).Pipeline is not { } pipeline)
            {
                RunHealth.Warn("SUPER-D014", "Send Splunk Event needs a working Splunk destination in the Super.Siem settings. No event was sent.");
                return false;
            }
            if (Finish(record) is not { } item) return false;
            bool accepted = pipeline.TryEnqueuePrepared(target.Apply(item));
            if (!accepted) RunHealth.Warn("SUPER-D008", "The queue for Splunk did not accept a security event.");
            return accepted;
        }

        /// <summary>Whether every destination has written the record. A registered sink can only confirm admission.</summary>
        internal bool Deliver(SecurityRecord record)
        {
            if (Finish(record) is not { } item) return false;
            var sent = Takers(record).Select(pipeline => (Pipeline: pipeline, Number: pipeline?.TryEnqueueForReceipt(item))).ToArray();
            // Ask every destination before waiting for one, so that they all share the same time limit.
            long start = Environment.TickCount64;
            foreach (var (pipeline, _) in sent) pipeline?.BeginFlush(start);
            bool delivered = settings.Destinations.All(destination => destination.Confirms);
            // An earlier event that is missing or not confirmed yet says nothing about this one.
            foreach (var (pipeline, number) in sent) delivered &= number != null && pipeline!.AwaitReceipt(number.Value, start);
            if (settings.RegisteredSinks) delivered &= owner.TryPublishRecord(item, everySink: true);
            Trace(record, item);
            if (!delivered) RunHealth.Warn("SUPER-D009", "A security event destination did not confirm the test event.");
            return delivered;
        }

        // The destinations that take this record. One that this machine cannot use has no pipeline.
        private IEnumerable<SinkPipeline?> Takers(SecurityRecord record) =>
            _destinations.Where(destination => destination.Settings.Takes(record.Kind)).Select(destination => destination.Pipeline);

        private SinkEvent? Finish(SecurityRecord record)
        {
            var item = record.Build();
            if (item == null) RunHealth.Warn("SUPER-D014", "A security event above 64 KiB was withheld.");
            return item;
        }

        // ETW never says whether anybody listens. It does not count as a destination that accepts or confirms.
        // A listener inside this process runs on the workflow's thread and can hold it up, so this always comes last.
        private void Trace(SecurityRecord record, SinkEvent item)
        {
            // A failed configuration closes every queue for this record, so it must not reach ETW either.
            if (record.Traced || RuntimeScope.Settings is RunConfiguration { Failed: true } ||
                !settings.Destinations.Any(destination => destination.Traced && destination.Takes(record.Kind))) return;
            record.Traced = true;
            SecurityTrace.Log.Write(item);
        }

        public void Dispose()
        {
            Actions.Settle();
            // Close them together. One after the other, each stuck destination would add its own wait to the run. Only a
            // destination that is out of time knows what it lost, and it writes this to the log before it ends.
            SinkShutdown.Drain([.. _destinations.Select(destination => destination.Pipeline).OfType<SinkPipeline>()], ends: true);
        }
    }
}
