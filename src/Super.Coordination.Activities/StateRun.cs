namespace Super.Coordination.Activities;

/// <summary>State of one execution of a <see cref="SharedStateScope"/>. It stays in memory, because the scope blocks persistence.</summary>
internal abstract class StateRun(SharedState state)
{
    private readonly TimeSpan _started = state.Clock.Now;
    private int _left;

    internal LeaseTarget Target => state.Target;
    internal Clock Clock => state.Clock;
    internal TimeSpan Elapsed => Clock.Now - _started;

    /// <summary>The body must not start before this time on <see cref="Clock"/>.</summary>
    internal TimeSpan StartAt { get; private protected set; }

    internal bool Waited { get; set; }
    internal bool Closing { get; set; }
    internal bool Canceled { get; set; }

    /// <summary>Whether the body ran to its end or failed. Null when it did not run or was canceled.</summary>
    internal bool? Succeeded { get; set; }

    /// <summary>Thrown at the end. It is the body's own exception when that one failed.</summary>
    internal Exception? Failure { get; set; }

    /// <summary>Asks the server once. Sets <see cref="Failure"/> or throws when the body must not run.</summary>
    private protected abstract Task EnterAsync(CancellationToken cancellation);

    /// <summary>
    /// Tells the server how the body ended. It never throws. The closing step and an abort can both call it, and only
    /// the first call reports.
    /// </summary>
    internal Task LeaveAsync() => Interlocked.Exchange(ref _left, 1) == 0 ? ReportEndAsync() : Task.CompletedTask;

    private protected virtual Task ReportEndAsync() => Task.CompletedTask;

    /// <summary>Shortens a running <see cref="LeaveAsync"/>, because the job was canceled after its body had ended.</summary>
    internal virtual void Hurry() { }

    internal Task AskAsync(CancellationToken cancellation) => TryAsync(EnterAsync(cancellation), cancellation);

    /// <summary>Asks the circuits around a scope that has waited whether its body may still run.</summary>
    internal Task AskAsync(IEnumerable<CircuitRun> circuits, string scope, CancellationToken cancellation)
    {
        return TryAsync(AskAll(), cancellation);

        async Task AskAll()
        {
            foreach (var circuit in circuits) await circuit.AdmitAsync(scope, cancellation).ConfigureAwait(false);
        }
    }

    private async Task TryAsync(Task asking, CancellationToken cancellation)
    {
        // Stop waiting at once when the job is canceled. Not every driver reacts in time.
        try { await asking.WaitAsync(cancellation).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = ex;
        }
    }
}
