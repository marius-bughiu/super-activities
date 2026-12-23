using System.Activities.Tracking;

namespace Super.Coordination.Activities;

/// <summary>
/// Workflow extension with the locks from Acquire Lock that one run has not released yet. Without it, a
/// workflow that ends before Release Lock would renew them until the process ends.
/// </summary>
internal sealed class KeptLocks : TrackingParticipant, IDisposable
{
    private readonly List<LeaseSession> _kept = [];
    private bool _ended;

    // The engine disposes the extensions of a workflow at its end, but not after an abort. That one is only tracked.
    internal KeptLocks() => TrackingProfile = new TrackingProfile
    {
        // The engine caches the queries of a profile under its name.
        Name = "Super.Coordination.Activities",
        Queries = { new WorkflowInstanceQuery { States = { WorkflowInstanceStates.Aborted } } }
    };

    internal void Keep(LeaseSession session)
    {
        lock (_kept)
        {
            _kept.RemoveAll(static kept => kept.IsClosed);
            _kept.Add(session);
            // An abort can arrive while Acquire Lock finishes.
            if (_ended) Dispose();
        }
    }

    protected override void Track(TrackingRecord record, TimeSpan timeout) => Dispose();

    public void Dispose()
    {
        lock (_kept)
        {
            _ended = true;
            foreach (var session in _kept) session.CloseAsync().Forget();
            _kept.Clear();
        }
    }
}
