namespace Super.Coordination.Activities;

/// <summary>
/// One hold on a resource, from opening the store to closing it. Renews the lease and reports a loss
/// before the server can admit another job. Any thread can close it, and only the first close does the work.
/// </summary>
internal sealed class LeaseSession(Func<ICoordinationStore> open, LeaseRequest request, Clock clock)
{
    /// <summary>Longest pause between two attempts. A freed resource stays unused for no longer than this.</summary>
    internal static readonly TimeSpan MaxPoll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstPoll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RetryRenewal = TimeSpan.FromSeconds(1);
    // A machine that slept past the deadline notices it after one step.
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(1);
    // A body on a busy machine needs several tenths of a second to stop. Short leases would leave it less.
    private static readonly TimeSpan LeastMargin = TimeSpan.FromSeconds(1);
    // The Robot ends a canceled job that takes longer than about three seconds to stop.
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _hurry = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private Task _acquiring = Task.CompletedTask;
    private Task _renewing = Task.CompletedTask;
    private Task<bool>? _closing;
    private ICoordinationStore? _store;
    private ILease? _lease;
    private long _deadline = long.MaxValue;

    /// <summary>Number of times the store was asked for a permit.</summary>
    internal int Attempts { get; private set; }

    /// <summary>True once the server answered that other jobs have every permit.</summary>
    internal bool Refused { get; private set; }

    /// <summary>The open store, or null before the first attempt.</summary>
    internal ICoordinationStore? Store => _store;

    /// <summary>True when the wait ended because nobody needs the permit any more.</summary>
    internal bool IsOver => _store?.IsOver == true;

    /// <summary>Completes when the lease is lost. Stays pending after an ordinary close.</summary>
    internal Task Lost => _lost.Task;

    /// <summary>Compares the clock as well, because a busy process can delay the renewals past the deadline.</summary>
    internal bool IsLost => _lost.Task.IsCompleted || clock.Now >= Deadline;

    internal bool IsClosed => _closing is not null;

    internal bool IsHeld => _lease is not null && !IsClosed && !IsLost;

    private TimeSpan Deadline => new(Interlocked.Read(ref _deadline));

    /// <summary>
    /// Asks for a permit at least once and again until the wait ends. False means that other jobs kept them
    /// all, or that <see cref="ICoordinationStore.IsOver"/>. A second call continues the wait of the first.
    /// </summary>
    internal Task<bool> AcquireAsync(TimeSpan wait, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (IsClosed) return Task.FromCanceled<bool>(new CancellationToken(canceled: true));
            var attempt = Task.Run(() => PollAsync(wait, cancellation), CancellationToken.None);
            _acquiring = attempt;
            return attempt;
        }
    }

    private async Task<bool> PollAsync(TimeSpan wait, CancellationToken cancellation)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _stop.Token);
        var started = clock.Now;
        _store ??= open();
        for (var pause = FirstPoll; ; pause = Min(pause * 2, MaxPoll))
        {
            either.Token.ThrowIfCancellationRequested();
            CoordinationStoreException? outage = null;
            Attempts++;
            try
            {
                await _store.ConnectAsync(either.Token).ConfigureAwait(false);
                var asked = clock.Now;
                var lease = await _store.TryAcquireAsync(request, either.Token, () => asked = clock.Now).ConfigureAwait(false);
                if (lease is not null && clock.Now >= GetDeadline(lease, asked))
                {
                    // Another job may have the permit by now. The body must not start without protection.
                    await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
                    throw new CoordinationStoreException("The server took longer to answer than the lease lasts. Raise Lease duration.");
                }
                if (lease is not null)
                {
                    Hold(lease, asked);
                    return true;
                }
                if (IsOver) return false;
                Refused = true;
            }
            // A server that never answered fails the activity at once. A job that already waits for its turn
            // outlasts a short outage.
            catch (CoordinationStoreException ex) when (Refused) { outage = ex; }

            var left = wait - (clock.Now - started);
            if (left <= TimeSpan.Zero) return outage is null ? false : throw outage;
            // Random pauses keep waiting jobs from asking in step. There is no queue between them.
            await clock.Delay(Min(left, pause * (0.5 + Random.Shared.NextDouble() / 2)), either.Token).ConfigureAwait(false);
        }
    }

    private void Hold(ILease lease, TimeSpan asked)
    {
        Confirm(lease, asked);
        _lease = lease;
        _renewing = Task.Run(() => RenewAsync(lease, asked));
    }

    private void Confirm(ILease lease, TimeSpan asked) => Interlocked.Exchange(ref _deadline, GetDeadline(lease, asked).Ticks);

    // Count from before the request was sent. The server started its own count later, so this one ends first.
    // The rest of the lease gives the body time to stop before the server admits another job.
    private static TimeSpan GetDeadline(ILease lease, TimeSpan asked) =>
        asked + Min(lease.Validity * 0.9, lease.Validity - LeastMargin);

    private async Task RenewAsync(ILease lease, TimeSpan confirmed)
    {
        try
        {
            // Count from the same time as the deadline. After a slow answer the next request is due at once.
            var next = confirmed + lease.Interval;
            while (clock.Now is var now && now < Deadline)
            {
                var pause = Min(next, Deadline) - now;
                if (pause > TimeSpan.Zero)
                {
                    await clock.Delay(Min(pause, Step), _stop.Token).ConfigureAwait(false);
                    continue;
                }
                var held = await AskAsync(lease, Deadline - now).ConfigureAwait(false);
                if (held == false) break;
                if (held == true) Confirm(lease, now);
                next = held == true ? now + lease.Interval : clock.Now + RetryRenewal;
            }
        }
        // Nothing would protect the body without renewals. Treat any failure as a loss.
        catch (Exception) { }
        if (!_stop.IsCancellationRequested) _lost.TrySetResult();
    }

    /// <summary>Null when the server gave no answer. A request can hang, so the wait for it ends with the lease.</summary>
    private async Task<bool?> AskAsync(ILease lease, TimeSpan left)
    {
        using var call = new CancellationTokenSource();
        var answer = lease.RenewAsync(call.Token);
        // A close lets the request finish. Canceling it could break the connection that the release needs.
        if (!await clock.EndsWithin(answer, left, _stop.Token).ConfigureAwait(false) && !_stop.IsCancellationRequested)
        {
            call.Cancel();
            answer.Forget();
            return null;
        }
        try { return await answer.ConfigureAwait(false); }
        catch (Exception) when (!_stop.IsCancellationRequested) { return null; }
    }

    /// <summary>
    /// Stops renewing, gives the permit back and closes the store. True when the lease was still held.
    /// Continues in the background when the caller stops waiting. A <paramref name="result"/> takes the
    /// place of the release and tells whether the server accepted it.
    /// </summary>
    internal Task<bool> CloseAsync(Func<Task<bool>>? result = null)
    {
        lock (_gate) return _closing ??= Task.Run(() => FinishAsync(result));
    }

    /// <summary>
    /// Closes and waits briefly for the server. Returns a problem instead of throwing it, because it must
    /// not hide the outcome of the body.
    /// </summary>
    internal async Task<(bool Held, string? Problem)> EndAsync(Func<Task<bool>>? result = null)
    {
        // The server accepts a result only from the holder, so its answer counts and not our own clock.
        var held = result is not null || !IsLost;
        var closing = CloseAsync(result);
        // Without its result a finished step would run again. The lease still protects it, so use that time.
        if (result is not null && Deadline - clock.Now - EndLimit is var more && more > TimeSpan.Zero)
            await clock.EndsWithin(Task.WhenAny(closing, _hurry.Task), more, CancellationToken.None).ConfigureAwait(false);
        if (!await clock.EndsWithin(closing, EndLimit, CancellationToken.None).ConfigureAwait(false))
        {
            closing.Forget();
            return (held, "The server did not answer in time.");
        }
        try { return (await closing.ConfigureAwait(false) && held, null); }
        catch (CoordinationStoreException ex) { return (held, ex.Message); }
        // The text of any other error could show the connection string.
        catch (Exception ex) { return (held, $"The request failed ({ex.GetType().Name})."); }
    }

    /// <summary>
    /// Limits the wait for a result to that for a release, because the job is canceled. The attempts to
    /// record the result continue in the background while the process lives.
    /// </summary>
    internal void Hurry() => _hurry.TrySetResult();

    private async Task<bool> FinishAsync(Func<Task<bool>>? result)
    {
        _stop.Cancel();
        // The caller of AcquireAsync gets its failure. Only a permit won in the meantime matters here.
        try { await _acquiring.ConfigureAwait(false); }
        catch (Exception) { }
        await _renewing.ConfigureAwait(false);
        try
        {
            if (_lease is null) return true;
            while (result is not null)
            {
                try { return await result().ConfigureAwait(false); }
                catch (CoordinationStoreException) when (clock.Now + RetryRenewal < Deadline) { }
                await clock.Delay(RetryRenewal, CancellationToken.None).ConfigureAwait(false);
            }
            return await _lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // The server frees what is left when the connection or the lease ends.
            try { if (_store is not null) await _store.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
