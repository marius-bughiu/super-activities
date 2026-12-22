using System.Activities;
using System.Activities.Hosting;
using System.Activities.Tracking;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant : IWorkflowInstanceExtension, IDisposable
{
    internal const int BufferCapacity = 256;
    private List<ActivityStateRecord>? _early;
    private int _dropped;
    private bool _bound;

    // The factory runs before Execute and before a Robot settings reader is available. Leave
    // TrackingProfile null: CoreWF materializes Arguments lazily on first read for such records.
    // ReadArguments only touches them after an extension opts in. Never ask for Variables.
    internal ExtensionDispatchTrackingParticipant()
    {
        IsProvider = true;
        Failures = new ExtensionFailureTracker();
        _getChildren = WorkflowInspectionServices.GetActivities;
    }

    internal WorkflowInstanceProxy? Instance { get; private set; }
    internal bool IsProvider { get; }
    internal bool Ready => !IsProvider || _bound;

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

    private void Buffer(ActivityStateRecord record)
    {
        // WF delivers tracking records serially and waits for each flush before continuing.
        // Copy identity only. A raw ActivityInfo retains the live instance and its environment.
        _early ??= new();
        if (_early.Count == BufferCapacity)
        {
            _dropped++;
            return;
        }
        var a = record.Activity;
        var identity = new ActivityInfo(a.Name, a.Id, a.InstanceId, a.TypeName);
        _early.Add(new ActivityStateRecord(record.InstanceId, record.RecordNumber, identity, record.State));
    }

    internal void BindProvider(bool captureArguments)
    {
        if (Ready) return;
        _bound = true;
        if (_dropped > 0)
            RuntimeScope.Log($"Super pre-binding buffer full. Dropped {_dropped} activity records. Move Super Initialize first.",
                TraceEventType.Warning);

        // Route replay through the same failure guards. No arguments are available before binding.
        if (_early != null)
        {
            foreach (var record in _early) Track(record, TimeSpan.Zero);
            _early = null;
        }
        _captureArguments = captureArguments;
    }

    public void Dispose()
    {
        _early = null;
        using var scope = new RuntimeScope(_runtime, _settings);
        Extensions.ReleaseOwned();
    }
}
