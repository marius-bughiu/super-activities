using System.Activities;

namespace Super.TestFixtures;

/// <summary>
/// Handles the faults of its body and starts it again, so one scope outlives many faults.
/// With <paramref name="succeeds"/> it also handles the last one and closes. Otherwise it passes that fault on.
/// </summary>
public sealed class KeepTrying(Activity body, int attempts, bool succeeds) : NativeActivity
{
    private readonly Variable<int> _started = new();

    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        metadata.AddChild(body);
        metadata.AddImplementationVariable(_started);
    }

    protected override void Execute(NativeActivityContext context) => Start(context);

    private void Start(NativeActivityContext context)
    {
        _started.Set(context, _started.Get(context) + 1);
        context.ScheduleActivity(body, OnCompleted, OnFaulted);
    }

    private void OnFaulted(NativeActivityFaultContext context, Exception error, ActivityInstance child)
    {
        if (!succeeds && _started.Get(context) >= attempts) return;
        context.CancelChild(child);
        context.HandleFault();
    }

    private void OnCompleted(NativeActivityContext context, ActivityInstance child)
    {
        if (child.State != ActivityInstanceState.Closed && !context.IsCancellationRequested &&
            _started.Get(context) < attempts) Start(context);
    }
}
