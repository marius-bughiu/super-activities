using Super.Shared;

namespace Super.Http.Activities;

internal sealed class OAuthCache
{
    private const int Capacity = 128;
    // Protects the memory and is never held while the disk works, because a file can be in use for seconds.
    private readonly object _gate = new();
    // One disk access at a time. Whoever needs both takes this one first.
    private readonly SemaphoreSlim _diskTurn = new(1, 1);
    private readonly Func<DateTimeOffset> _now;
    private readonly OAuthDisk _disk;
    private readonly Dictionary<(string Key, bool Disk), OAuthResult> _tokens = new();
    private readonly Dictionary<(string Key, bool Disk), Flight> _pending = new();
    private long _generation;
    private int _active;

    // One look at the disk and one acquisition for all callers with the same key. It runs on its
    // own token because the provider can consume a refresh token or assertion on first use.
    // Cancelling one caller must not make the others replay that grant.
    private sealed class Flight(long generation)
    {
        internal long Generation { get; } = generation;
        internal int Callers { get; set; }
        // Whether the token was on the disk. It can then end too early for a caller that joined with a longer skew.
        internal bool Stored { get; set; }
        // Never disposed. The last caller can cancel it after the request ended.
        internal CancellationTokenSource Stop { get; } = new();
        internal TaskCompletionSource<OAuthResult> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal static OAuthCache Shared { get; } = new();

    internal OAuthCache(Func<DateTimeOffset>? now = null, OAuthDisk? disk = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _disk = disk ?? new OAuthDisk();
    }

    // nextKey returns the key that the caller will use after it stores a rotated
    // refresh token. The same result is then available under both keys.
    internal async Task<OAuthResult> GetAsync(string key, bool disk, TimeSpan skew,
        Func<CancellationToken, Task<OAuthResult>> acquire, CancellationToken cancellation,
        Func<OAuthResult, string?>? nextKey = null)
    {
        if (!ValidKey(key) || skew < TimeSpan.Zero) throw new ArgumentException("Invalid OAuth cache request.");
        // A memory-only request must never authorize disk storage, even when
        // another workflow is acquiring a token with identical credentials.
        var id = (key, disk);
        bool readDisk = disk;
        while (true)
        {
            Flight? flight;
            bool first = false;
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!_pending.TryGetValue(id, out flight))
                {
                    if (_tokens.TryGetValue(id, out var hit) && hit.ExpiresAt - _now() > skew) return hit;
                    if (_active >= Capacity)
                        throw new InvalidOperationException("Too many concurrent OAuth token requests.");
                    flight = new Flight(_generation);
                    _pending.Add(id, flight);
                    _active++;
                    first = true;
                }
                flight.Callers++;
            }
            if (first) _ = RunAsync(id, flight, readDisk ? skew : null, acquire, nextKey);

            try
            {
                var result = await flight.Done.Task.WaitAsync(cancellation).ConfigureAwait(false);
                if (!flight.Stored || result.ExpiresAt - _now() > skew) return result;
                readDisk = false;
            }
            // This caller joined after all others had cancelled. Now that the
            // old request has ended, it can acquire with its own resources.
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && flight.Done.Task.IsCanceled) { }
            finally { Leave(flight); }
        }
    }

    // On its own thread, because the wait for a file blocks it.
    private async Task OnDiskAsync(Action access, CancellationToken cancellation)
    {
        await _diskTurn.WaitAsync(cancellation).ConfigureAwait(false);
        try { await Task.Run(access, CancellationToken.None).ConfigureAwait(false); }
        finally { _diskTurn.Release(); }
    }

    private void Leave(Flight flight)
    {
        lock (_gate)
        {
            if (--flight.Callers > 0 || flight.Done.Task.IsCompleted) return;
        }
        // Cancellation callbacks run inline. Never hold the lock for them.
        flight.Stop.Cancel();
    }

    // skew: For the token on the disk, or null to ask the provider at once
    private async Task RunAsync((string Key, bool Disk) id, Flight flight, TimeSpan? skew,
        Func<CancellationToken, Task<OAuthResult>> acquire, Func<OAuthResult, string?>? nextKey)
    {
        OAuthResult? result = null;
        Exception? failure = null;
        try
        {
            if (skew != null && await FindAsync(id, flight, skew.Value).ConfigureAwait(false) is { } stored) result = stored;
            else
            {
                flight.Stop.Token.ThrowIfCancellationRequested();
                result = await AcquireAsync(id, flight, acquire, nextKey).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            // Acquisition supplies the public, sanitized error. Share only this
            // attempt's outcome. A failed refresh must never poison the cache.
            failure = error;
        }
        lock (_gate)
        {
            _active--;
            if (flight.Generation == _generation) _pending.Remove(id);
            if (failure is OperationCanceledException && flight.Stop.IsCancellationRequested)
                flight.Done.SetCanceled(flight.Stop.Token);
            else if (failure != null) flight.Done.SetException(failure);
            else flight.Done.SetResult(result!);
        }
        // Mark a failure as observed when no caller is left to receive it.
        _ = flight.Done.Task.Exception;
    }

    private async Task<OAuthResult> AcquireAsync((string Key, bool Disk) id, Flight flight,
        Func<CancellationToken, Task<OAuthResult>> acquire, Func<OAuthResult, string?>? nextKey)
    {
        var result = await acquire(flight.Stop.Token).ConfigureAwait(false);
        string? next = nextKey?.Invoke(result);
        string[] keys = next == null ? [id.Key] : [id.Key, next];
        Check();
        // Keep a complete response even after the last caller has left.
        // Its grant can be spent. A token without a lifetime is never reused.
        if (id.Disk && result.ExpiresAt != null)
            await OnDiskAsync(() =>
            {
                lock (_gate)
                    if (flight.Generation != _generation) return;
                // Clear waits for its turn and then removes what this writes.
                _disk.Write(keys, result, _now());
            }, CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            // The token can have expired while the disk was in use.
            Check();
            if (flight.Generation == _generation && result.ExpiresAt != null)
                Put(_tokens, Capacity, result, keys.Select(key => (key, id.Disk)).ToArray());
        }
        return result;

        void Check()
        {
            if (!ValidSize(result) || result.ExpiresAt <= _now())
                throw new InvalidOperationException("The OAuth token is invalid or expired.");
        }
    }

    private async Task<OAuthResult?> FindAsync((string Key, bool Disk) id, Flight flight, TimeSpan skew)
    {
        OAuthResult? stored = null;
        await OnDiskAsync(() => stored = _disk.Read(id.Key), flight.Stop.Token).ConfigureAwait(false);
        lock (_gate)
        {
            // A token that was read before the cache was cleared must not come back.
            if (stored == null || flight.Generation != _generation || !(stored.ExpiresAt - _now() > skew)) return null;
            Put(_tokens, Capacity, stored, id);
            flight.Stored = true;
            return stored;
        }
    }

    internal void Clear(bool disk)
    {
        if (!disk)
        {
            Reset();
            return;
        }
        // Nobody can read a token from the disk between the two steps.
        _diskTurn.Wait();
        try
        {
            Reset();
            _disk.Clear();
        }
        finally { _diskTurn.Release(); }

        void Reset()
        {
            lock (_gate)
            {
                // Detached requests can still finish for their original callers.
                // They cannot replace a newer token or remove its pending request.
                _generation++;
                _pending.Clear();
                _tokens.Clear();
            }
        }
    }

    // Make room for all keys before adding any. The two keys of a rotation must not
    // evict each other, or the next call could send a refresh token that is already spent.
    internal static void Put<TKey>(Dictionary<TKey, OAuthResult> entries, int capacity, OAuthResult result,
        params TKey[] keys) where TKey : notnull
    {
        foreach (var key in keys) entries.Remove(key);
        int excess = entries.Count + keys.Distinct().Count() - capacity;
        foreach (var old in entries.OrderBy(entry => entry.Value.ExpiresAt).Take(excess).ToArray())
            entries.Remove(old.Key);
        foreach (var key in keys) entries[key] = result;
    }

    internal static bool ValidKey(string key) =>
        key is { Length: 64 } && key.All(c => c is >= 'A' and <= 'F' or >= '0' and <= '9');

    internal static bool ValidSize(OAuthResult result) =>
        result.AccessToken is { Length: > 0 and <= 16_384 } &&
        result.Scopes is { Length: <= 4096 } && result.RefreshToken is null or { Length: <= 16_384 };
}
