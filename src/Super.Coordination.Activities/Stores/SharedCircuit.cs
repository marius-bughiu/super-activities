namespace Super.Coordination.Activities;

/// <summary>
/// Changes a circuit on the server. The rules run here, and the server accepts the new state only if no other
/// job has changed the old one in the meantime. One of several jobs therefore makes each change, and the
/// rules exist once for all servers. A closed circuit needs one request.
/// </summary>
internal sealed class SharedCircuit(SharedState state)
{
    // Each lost attempt is a change by another job. Failures stop changing the state once the circuit is open.
    private const int MostAttempts = 50;

    /// <param name="change">Returns the new state, or null to keep the old one. It runs again after another job's change.</param>
    /// <param name="window">How long failures count.</param>
    /// <param name="cancellation">Ends the wait for the server.</param>
    /// <returns>
    /// The state on the server's clock before and after the change. The second is null when nothing changed. The
    /// last value is the time on the clock of this job just before it asked the server for <c>Now</c>.
    /// </returns>
    internal async Task<(Circuit Before, Circuit? After, long Now, TimeSpan Asked)> ChangeAsync(Func<Circuit, long, Circuit?> change,
        CancellationToken cancellation, TimeSpan window = default)
    {
        await using var store = state.Open();
        await store.ConnectAsync(cancellation).ConfigureAwait(false);
        for (var attempt = 1; attempt <= MostAttempts; attempt++)
        {
            var asked = state.Clock.Now;
            var answer = await store.AskAsync(new(RecordOperation.Read, state.Target.Key), cancellation).ConfigureAwait(false);
            var (now, owner, before) = Circuit.Read(answer.Outputs);
            if (change(before, now) is not { } after) return (before, null, now, asked);
            answer = await store.AskAsync(new(RecordOperation.Swap, state.Target.Key, Guid.NewGuid().ToString("N"),
                after.GetRetention(window, now), after.ToString(), Previous: owner), cancellation).ConfigureAwait(false);
            if (answer.State == RecordState.Changed) return (before, after, now, asked);
            await state.Clock.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1, 50)), cancellation).ConfigureAwait(false);
        }
        throw new CoordinationStoreException("Other jobs kept changing the circuit at the same time.");
    }
}
