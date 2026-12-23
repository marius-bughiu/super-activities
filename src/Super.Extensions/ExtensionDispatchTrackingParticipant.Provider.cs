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
}

internal sealed partial class ExtensionDispatchTrackingParticipant : IWorkflowInstanceExtension, IDisposable
{
    internal const int BufferCapacity = 256;
    private List<(object Record, DateTime Time)>? _early;
    private int _dropped;
    private bool _bound;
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
    internal bool Ready => !_stopped && !_suspended && Configuration?.Failed != true && (!IsProvider || _bound);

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

    public void Dispose()
    {
        _early = null;
        using var scope = new RuntimeScope(_runtime, _settings);
        EndProvenance();
        CompleteVolume(failed: true, elapsed: null);
        _metadata = null;
        Timings.Clear();
        _matches = null;
        _positions = null;
        _faults = null;
        RetireBinding();
        try { Extensions.ReleaseOwned(); }
        finally
        {
            var binding = _failedBinding ?? Configuration;
            binding?.Health.Finish(binding, fromDispatcher: true);
            ValueRedaction.Report(binding);
        }
    }
}
