using System.Activities;
using System.Activities.Hosting;
using System.Activities.Tracking;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

// Internal companions may own buffers that must be cleared even when the
// public completion event is unavailable. Implementations must be idempotent.
internal interface IBindingCleanup
{
    void Release(RunContext binding);

    /// <summary>Send what is still held back. The run counts its deliveries next.</summary>
    void Finish(RunContext binding) { }
}

internal sealed partial class ExtensionDispatchTrackingParticipant : IWorkflowInstanceExtension, IDisposable
{
    internal const int BufferCapacity = 256;
    private List<(object Record, DateTime Time)>? _early;
    private int _dropped;
    /// <summary>
    /// Activity state records that no extension has seen or will see, although the workflow delivered them. A
    /// recording that claims to have the whole run has to add them.
    /// </summary>
    internal long LostStates { get; private set; }
    /// <summary>
    /// False if the host tracks only a part of the workflow. LostStates leaves out the activities outside it. A run in
    /// code has no workflow instance.
    /// </summary>
    internal bool SeesWholeWorkflow => Instance == null || ReferenceEquals(_root, Instance.WorkflowDefinition);
    private bool _bound;
    private bool _unloaded;
    internal bool Unloaded => _unloaded;
    // A policy that blocks the run gets its event out before the binding, and nothing follows it.
    private bool _announcing;
    private TimeSpan _hostTimeout;
    private RunConfiguration? _failedBinding;

    internal ExtensionDispatchTrackingParticipant()
    {
        IsProvider = true;
        Failures = new ExtensionFailureTracker();
        _getChildren = WorkflowInspectionServices.GetActivities;
        Subscribe(Extensions);
    }

    internal WorkflowInstanceProxy? Instance { get; private set; }
    internal bool IsProvider { get; }
    internal bool Ready => !_stopped && !_suspended && Configuration?.Failed != true && (!IsProvider || _bound || _announcing);

    private WorkflowReload? _persistence;
    IEnumerable<object> IWorkflowInstanceExtension.GetAdditionalExtensions() => [_persistence ??= new WorkflowReload(this)];

    void IWorkflowInstanceExtension.SetInstance(WorkflowInstanceProxy instance)
    {
        Instance = instance;
        // A self-hosted caller can deliberately track a subtree instead of the host root.
        if (IsProvider) _root = instance.WorkflowDefinition;
    }

    internal bool ConfirmProvider(Guid id) =>
        !_stopped && Instance?.Id == id && _root != null && ReferenceEquals(Instance.WorkflowDefinition, _root);

    private void Buffer(TrackingRecord record)
    {
        // WF delivers tracking records serially and waits for each flush before continuing.
        // Copy identity only. A raw ActivityInfo retains the live instance and its environment.
        _early ??= new();
        if (_early.Count == BufferCapacity)
        {
            _dropped++;
            if (record is ActivityStateRecord) LostStates++;
            return;
        }
        var id = record.InstanceId;
        var number = record.RecordNumber;
        object? snapshot = record switch
        {
            ActivityStateRecord a => new ActivityStateRecord(id, number, Identity(a.Activity), a.State),
            ActivityScheduledRecord s => new ActivityScheduledRecord(id, number,
                s.Activity == null ? null : Identity(s.Activity), Identity(s.Child)),
            CancelRequestedRecord c => new CancelRequestedRecord(id, number,
                c.Activity == null ? null : Identity(c.Activity), Identity(c.Child)),
            BookmarkResumptionRecord b => new BookmarkResumptionRecord(id, number,
                b.BookmarkScope, b.BookmarkName, Identity(b.Owner)),
            FaultPropagationRecord f => SnapshotFault(f, f.EventTime),
            WorkflowInstanceRecord w => new WorkflowInstanceRecord(id, number, w.ActivityDefinitionId, w.State),
            _ => null
        };
        if (snapshot != null) _early.Add((snapshot, record.EventTime));
    }

    internal void SuspendAfterFailure(RunConfiguration? binding)
    {
        // A failed binding never becomes the dispatcher's capture policy. Keep
        // its Robot and failure state for the summary until a retry succeeds.
        _failedBinding = binding;
        Suspend();
    }

    internal void BindProvider(bool captureArguments)
    {
        _failedBinding = null;
        if (Ready) return;
        _bound = true;
        if (_dropped > 0)
            RunHealth.Warn("SUPER-D010", $"Super pre-binding buffer full. Dropped {_dropped} tracking records. Move Super Initialize first.",
                TraceEventType.Warning);

        // Route replay through the same failure guards. No arguments are available before binding.
        if (_early != null)
        {
            foreach (var (record, time) in _early) TrackSafely(record, time);
            _early = null;
        }
        if (_dropped > 0) Timings.LoseStarts();
        _captureArguments = captureArguments;
    }

    internal SavedSegment? SaveSegment() => _metadata?.Trace.Save() is { } segment ? segment with { OpenSpans = SaveSpans() } : null;

    /// <summary>The host supplied the extensions, and no Super Initialize has bound them to a job.</summary>
    internal bool HostOnly => HostConfiguration != null && !Initialized && Ready && Configuration?.Disabled != true;

    /// <summary>Continue after the part that saved the workflow, before Super Initialize or without one.</summary>
    internal void Continue(SavedSegment earlier)
    {
        if (Instance is not { } workflow) return;
        lock (_gate)
        {
            _metadata ??= new();
            _metadata.Trace.Resume(earlier);
            _metadata.Trace.Identify(null, workflow.Id);
            if (_run != null) ReplaceContext(new RunContext(workflow.Id, _metadata, Policy.Redaction));
            ResumeSpans(earlier.OpenSpans);
        }
    }

    /// <summary>The state is saved. Send the rest of this segment before the host continues.</summary>
    internal void Unload(TimeSpan wait)
    {
        _unloaded = true;
        SinkPipeline.RunWithin(wait, () =>
        {
            Configuration?.Health.Sinks.BeginFlush();
            Dispose();
        });
    }

    public void Dispose() => SinkPipeline.ShareTimeouts(ReleaseRun);

    private void ReleaseRun()
    {
        _early = null;
        using var scope = new RuntimeScope(_runtime, _settings);
        EndProvenance();
        FinishActivities();
        FinishDelivery();
        _metadata = null;
        Timings.Clear();
        _matches = null;
        _positions = null;
        _faults = null;
        _handling = null;
        SummaryState = null;
        AiUsageState = null;
        RetireBinding();
        try { Extensions.ReleaseOwned(); }
        finally
        {
            var binding = _failedBinding ?? Configuration;
            // The process can end after an unload. Activities such as Track Event ask for no flush at the end of a run.
            if (_unloaded) binding?.Health.Sinks.Flush();
            binding?.Health.Finish(binding, fromDispatcher: true);
            ValueRedaction.Report(binding);
        }
    }
}
