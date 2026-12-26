using System.Activities;
using System.Runtime.CompilerServices;
using Super.Audit.Activities;
using Super.Extensions;
using Super.Shared;
using TraceEventType = System.Diagnostics.TraceEventType;

[assembly: SuperExtension(typeof(AuditTrailExtension))]

namespace Super.Audit.Activities;

/// <summary>Keeps a signed hash chain of the run's security records. Off until the machine's operator enables it.</summary>
public sealed class AuditTrailExtension : IWorkflowEventExtension, IStaticActivityFilter,
    IBindingCleanup, IFaultTypeListener, IProtectedRecordConsumer, ISecurityRecordSink
{
    private readonly AuditTrailSettings _settings;
    // One host-supplied extension can serve several jobs. Each run has a chain of its own.
    private readonly ConditionalWeakTable<RunContext, Session> _sessions = new();

    /// <summary>Read the operator's settings for the current run.</summary>
    public AuditTrailExtension() : this(AuditTrailSettings.Source(SuperExtensions.CurrentSettings)) { }

    internal AuditTrailExtension(AuditTrailSettings settings) => _settings = settings;

    /// <inheritdoc />
    public string Name => "AuditTrail";

    /// <inheritdoc />
    public bool CapturesArguments => _settings.CaptureInputs;

    bool IProtectedRecordConsumer.ProtectRecords => _settings.CaptureInputs;

    bool IProtectedRecordConsumer.FingerprintInputs => _settings.CaptureInputs;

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
        if (RuntimeScope.Dispatcher is not { } owner) return;
        var session = For(owner, context.Run);
        session.Actions.Faulted(context);
        session.Offer(new SecurityRecord(owner, context.Run, context.EventTime, AuditChain.Fault, "Faulted").Fault(context));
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

    // An incomplete setting turns the trail off, so one that is on has a key and a destination.
    bool ISecurityRecordSink.IsActive(ExtensionDispatchTrackingParticipant owner) => _settings.Enabled;

    // Business events and AI records, whether or not the forwarder is on.
    bool ISecurityRecordSink.TryOffer(RunContext run, SecurityRecord record) =>
        RuntimeScope.Dispatcher is { } owner && For(owner, run).Offer(record);

    /// <summary>The trail of a run, if the operator turned it on.</summary>
    internal static AuditTrailExtension? In(ExtensionDispatchTrackingParticipant owner) => owner.Extensions.OfType<AuditTrailExtension>()
        .FirstOrDefault(extension => extension._settings.Enabled && !owner.Failures.IsDisabled(extension));

    internal const string Undelivered = "The audit trail could not send every attached file yet. They stay in the local folder, and a later run tries again.";

    /// <summary>Start a record of evidence for a step. Null without a trail, which the log then says.</summary>
    internal static Evidence? Open(ActivityContext context, Activity step, string kind, string label, string? controlId)
    {
        try
        {
            if (SuperExtensions.TryDispatcherFor(context) is { } owner && owner.Configuration?.Disabled != true && In(owner) is { } trail)
            {
                using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
                var run = owner.ContextFor(context.WorkflowInstanceId);
                var record = owner.Locate(run, new(step.DisplayName, step.Id, context.ActivityInstanceId, SecurityActivityMap.TypeName(step.GetType())),
                    kind, "Reported", out _);
                var id = Guid.NewGuid();
                record.DescribeEvidence(id, label, controlId);
                var session = trail.For(owner, run);
                return new(owner, record, id, session.Offer, session.Confirm, trail._settings.Evidence,
                    SuperExtensions.CaptureLogger("SUPER-D058"), SuperExtensions.CaptureLogger("SUPER-D059"));
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        if (!SuperExtensions.IsTurnedOff(context))
            SuperExtensions.LogDiagnostic(context, "SUPER-D058", "No evidence was recorded. Turn on the audit trail on this machine and run Super Initialize first.");
        return null;
    }

    /// <summary>Add what the job provenance collector of the same run found.</summary>
    internal void Describe(ExtensionDispatchTrackingParticipant owner, RunContext run, string kind, string json, DateTime time) =>
        For(owner, run).Offer(new SecurityRecord(owner, run, time, AuditChain.Package, "Reported").Describe(kind, json));

    void IBindingCleanup.Release(RunContext binding)
    {
        if (!_sessions.TryGetValue(binding, out var session)) return;
        _sessions.Remove(binding);
        session.Dispose();
    }

    void IBindingCleanup.Finish(RunContext binding)
    {
        if (_sessions.TryGetValue(binding, out var session)) session.Actions.Settle();
    }

    private Session For(ExtensionDispatchTrackingParticipant owner, RunContext run) =>
        _sessions.GetValue(run, _ => new Session(owner, run, _settings));

    private sealed class Session : IDisposable
    {
        private readonly ExtensionDispatchTrackingParticipant _owner;
        private readonly AuditTrailSink _sink;
        private readonly SinkPipeline _pipeline;
        private readonly CancellationTokenSource _stop = new();
        private long _withheld;

        internal SecurityActivityTracker Actions { get; }

        internal Session(ExtensionDispatchTrackingParticipant owner, RunContext run, AuditTrailSettings settings)
        {
            _owner = owner;
            Actions = new(owner, settings.Map, settings.CaptureInputs, fingerprints: true, record => Offer(record));
            var opening = new SecurityRecord(owner, run, DateTime.UtcNow, AuditChain.Started, "Started").Opening().Build();
            _sink = new(settings, opening!.Properties["Record"], SuperExtensions.CaptureLogger("SUPER-D030"));
            _pipeline = new(_sink, new()
            {
                // The sink counts what it loses. A second attempt would repeat records in the chain.
                DiagnosticName = "AuditTrail", Capacity = 2048, BatchSize = AuditTrailSink.BatchSize, MaxRetries = 0, DrainTimeout = settings.Flush
            });
            _sink.Lost = () => _pipeline.DroppedCount + _pipeline.FailedCount + Interlocked.Read(ref _withheld);
            var warn = SuperExtensions.CaptureLogger("SUPER-D059");
            using var flow = ExecutionContext.IsFlowSuppressed() ? (AsyncFlowControl?)null : ExecutionContext.SuppressFlow();
            _ = Task.Run(() => RecoverAsync(settings.Evidence, warn));
        }

        // Send the files that earlier runs left. The end of this run does not wait for it.
        private async Task RecoverAsync(EvidenceFiles files, Action<string, TraceEventType> warn)
        {
            bool complete = false;
            try { complete = await files.RecoverAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
            if (!complete && !_stop.IsCancellationRequested) warn(Undelivered, TraceEventType.Warning);
        }

        internal bool Offer(SecurityRecord record)
        {
            if (record.Build() is { } item) return _pipeline.TryEnqueuePrepared(item);
            Interlocked.Increment(ref _withheld);
            return false;
        }

        /// <summary>Whether the record is in the local chain. Null if that is not known in time, and it can still get there.</summary>
        internal bool? Confirm(SecurityRecord record)
        {
            if (record.Build() is not { } item)
            {
                Interlocked.Increment(ref _withheld);
                return false;
            }
            if (_pipeline.TryEnqueueForReceipt(item) is not { } number) return false;
            long start = Environment.TickCount64;
            _pipeline.BeginFlush(start);
            return _pipeline.AwaitResult(number, start);
        }

        public void Dispose()
        {
            _stop.Cancel();
            Actions.Settle();
            _sink.End = _owner.HasEnded ? AuditChain.Completed : _owner.Unloaded ? AuditChain.Suspended : AuditChain.Released;
            _pipeline.Dispose();
        }
    }
}
