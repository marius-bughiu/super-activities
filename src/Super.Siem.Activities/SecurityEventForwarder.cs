using System.Activities;
using System.Activities.Tracking;
using System.Runtime.CompilerServices;
using Super.Extensions;
using Super.Siem.Activities;

[assembly: SuperExtension(typeof(SecurityEventForwarder))]

namespace Super.Siem.Activities;

/// <summary>Records classified workflow actions and the run's outcome. Off until the machine's operator enables it.</summary>
public sealed class SecurityEventForwarder : IWorkflowEventExtension, IStaticActivityFilter,
    IBindingCleanup, IFaultTypeListener, IProtectedRecordConsumer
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
    public bool AppliesTo(Activity activity) => _settings.Enabled && RuntimeScope.Dispatcher is { } owner &&
        _settings.Map.Classify(SecurityActivityMap.TypeName(activity.GetType()),
            owner.Policy.Rules.For(activity).SecurityEvent) != null;

    /// <inheritdoc />
    public void OnActivityStarted(ExtensionExecutionContext context) { }

    /// <inheritdoc />
    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        string type = SecurityActivityMap.TypeName(context.DefinitionType);
        if (RuntimeScope.Dispatcher is not { } owner || !owner.AllowsRecord(context) ||
            _settings.Map.Classify(type, context.Settings.SecurityEvent) is not { } kind) return;
        var record = new SecurityRecord(owner, context.Run, context.EventTime, kind, context.State);
        record.Activity(context.Activity, type, context.Duration);
        if (_settings.CaptureInputs) record.Inputs(context, _settings.Map.ReadsSecret(type, kind));
        For(owner, context.Run).Action(record, context.Activity.InstanceId,
            typeFollows: context.State == ActivityStates.Faulted && owner.ObservesFaults);
    }

    void IFaultTypeListener.OnFaultPropagated(FaultPropagatedEvent context)
    {
        if (RuntimeScope.Dispatcher is { } owner)
            For(owner, context.Run).Settle(context.InstanceId, context.ExceptionType);
    }

    /// <inheritdoc />
    public void OnActivityFaulted(ActivityFaultEvent context)
    {
        if (RuntimeScope.Dispatcher is not { } owner) return;
        var session = For(owner, context.Run);
        session.Settle(context.FaultSource.InstanceId, context.Exception.TypeName);
        if (!context.Handled) session.UnhandledType = context.Exception.TypeName;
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
        if (RuntimeScope.Dispatcher is not { } owner) return;
        var session = For(owner, context.Run);
        session.Settle();
        var record = new SecurityRecord(owner, context.Run, context.EventTime,
            context.Outcome == RunOutcome.Faulted ? "run.faulted" : "run.completed", context.Outcome.ToString());
        record.Failure(session.UnhandledType);
        session.Offer(record);
    }

    void IBindingCleanup.Release(RunContext binding)
    {
        if (!_sessions.TryGetValue(binding, out var session)) return;
        _sessions.Remove(binding);
        session.Dispose();
    }

    internal static bool Send(ActivityContext context, string? name, Dictionary<string, object>? properties) =>
        Report(context, "business", (sender, session, record) =>
        {
            if (record.Business(name, properties, sender._settings.Properties)) return session.Offer(record);
            RunHealth.Warn("SUPER-D014", "Send Security Event needs a short fixed event name, such as AccessApproved. No event was sent.");
            return false;
        });

    internal static bool Test(ActivityContext context) =>
        Report(context, "test", (_, session, record) => session.Deliver(record));

    private static bool Report(ActivityContext context, string kind, Func<SecurityEventForwarder, Session, SecurityRecord, bool> send)
    {
        if (SuperExtensions.TryDispatcherFor(context) is not { Ready: true } owner ||
            owner.Configuration?.IsDisabled(typeof(SecurityEventForwarder)) == true ||
            owner.Extensions.OfType<SecurityEventForwarder>().FirstOrDefault(
                extension => extension._settings.Enabled && !owner.Failures.IsDisabled(extension)) is not { } sender) return false;
        using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        try
        {
            var run = owner.ContextFor(context.WorkflowInstanceId);
            return send(sender, sender.For(owner, run), new(owner, run, DateTime.UtcNow, kind, "Reported"));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not prepare a security event.");
            return false;
        }
    }

    private Session For(ExtensionDispatchTrackingParticipant owner, RunContext run) =>
        _sessions.GetValue(run, _ => new Session(owner, _settings));

    // The destinations of one run. A further destination is one more pipeline in the settings.
    private sealed class Session(ExtensionDispatchTrackingParticipant owner, SecuritySettings settings) : IDisposable
    {
        private readonly SinkPipeline[] _destinations = settings.Destinations.Select(open => open()).ToArray();
        private (SecurityRecord Record, string Instance)? _fault;
        internal string? UnhandledType { get; set; }

        /// <summary>Offer an action now, or as soon as the runtime names the exception that ended it.</summary>
        internal void Action(SecurityRecord record, string instance, bool typeFollows)
        {
            Settle();
            if (typeFollows) _fault = (record, instance);
            else Offer(record);
        }

        // An enclosing step that faults while unwinding gets no exception of its own.
        internal void Settle(string? instance = null, string? type = null)
        {
            if (_fault is not { } fault) return;
            _fault = null;
            if (fault.Instance == instance) fault.Record.Failure(type);
            Offer(fault.Record);
        }

        // Explicit admission skips latency sampling. The run's activity filters were applied before.
        internal bool Offer(SecurityRecord record)
        {
            if (Finish(record) is not { } item) return false;
            bool accepted = false;
            foreach (var destination in _destinations) accepted |= destination.TryEnqueueExplicit(item);
            if (settings.RegisteredSinks) accepted |= owner.TryPublishRecord(item);
            if (!accepted) RunHealth.Warn("SUPER-D008", "No destination accepted a security event.");
            return accepted;
        }

        /// <summary>Wait until every destination has written the record. A registered sink can only confirm admission.</summary>
        internal bool Deliver(SecurityRecord record)
        {
            if (Finish(record) is not { } item) return false;
            bool delivered = true;
            foreach (var destination in _destinations)
            {
                long failed = destination.FailedCount;
                delivered &= destination.EnqueueAndFlush(item) == SinkDrainResult.Drained && destination.FailedCount == failed;
            }
            if (settings.RegisteredSinks) delivered &= owner.TryPublishRecord(item);
            if (!delivered) RunHealth.Warn("SUPER-D009", "A security event destination did not confirm the test event.");
            return delivered;
        }

        private static SinkEvent? Finish(SecurityRecord record)
        {
            var item = record.Build();
            if (item == null)
                RunHealth.Warn("SUPER-D014", "A security event was withheld. Check the redaction policy and the size of its values.");
            return item;
        }

        public void Dispose()
        {
            Settle();
            foreach (var destination in _destinations) destination.Dispose();
        }
    }
}
