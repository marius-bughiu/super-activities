namespace Super.Http.Activities;

internal sealed class OAuthCache
{
    private const int Capacity = 128;
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly OAuthDisk _disk;
    private readonly Dictionary<(string Key, bool Disk), OAuthResult> _tokens = new();
    private readonly Dictionary<(string Key, bool Disk), TaskCompletionSource<OAuthResult>> _pending = new();
    private long _generation;
    private int _active;

    internal static OAuthCache Shared { get; } = new();

    internal OAuthCache(Func<DateTimeOffset>? now = null, string? testRoot = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _disk = new OAuthDisk(testRoot);
    }

    internal async Task<OAuthResult> GetAsync(string key, bool disk, TimeSpan skew,
        Func<CancellationToken, Task<OAuthResult>> acquire, CancellationToken cancellation)
    {
        if (!ValidKey(key) || skew < TimeSpan.Zero) throw new ArgumentException("Invalid OAuth cache request.");
        // A memory-only request must never authorize disk storage, even when
        // another workflow is acquiring a token with identical credentials.
        var id = (key, disk);
        long? generation = null;
        TaskCompletionSource<OAuthResult> flight;
        while (true)
        {
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                generation ??= _generation;
                if (generation != _generation) throw new OperationCanceledException("The OAuth cache was cleared.");
                if (!_pending.TryGetValue(id, out flight!))
                {
                    if (_tokens.TryGetValue(id, out var hit) && hit.ExpiresAt - _now() > skew) return hit;
                    if (disk && _disk.Read(key) is { } stored && stored.ExpiresAt - _now() > skew)
                    {
                        Remember(id, stored);
                        return stored;
                    }
                    if (_active >= Capacity)
                        throw new InvalidOperationException("Too many concurrent OAuth token requests.");
                    flight = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending.Add(id, flight);
                    _active++;
                    break;
                }
            }

            // Each waiter owns its cancellation. If the initiating workflow was
            // cancelled, another live caller can acquire with its own resources.
            try { return await flight.Task.WaitAsync(cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && flight.Task.IsCanceled) { }
        }

        OAuthResult? result = null;
        Exception? failure = null;
        try
        {
            result = await acquire(cancellation).ConfigureAwait(false);
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                var now = _now();
                if (!ValidSize(result) || result.ExpiresAt <= now)
                    throw new InvalidOperationException("The OAuth token is invalid or expired.");
                if (generation == _generation)
                {
                    if (disk) _disk.Write(key, result, now);
                    Remember(id, result);
                }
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
            if (generation == _generation) _pending.Remove(id);
            if (failure is OperationCanceledException && cancellation.IsCancellationRequested)
                flight.SetCanceled(cancellation);
            else if (failure != null) flight.SetException(failure);
            else flight.SetResult(result!);
        }
        return await flight.Task.ConfigureAwait(false);
    }

    internal void Clear(bool disk)
    {
        lock (_gate)
        {
            // Detached requests can still finish for their original callers.
            // They cannot replace a newer token or remove its pending request.
            _generation++;
            _pending.Clear();
            _tokens.Clear();
            if (disk) _disk.Clear();
        }
    }

    private void Remember((string Key, bool Disk) id, OAuthResult result)
    {
        if (_tokens.Count >= Capacity && !_tokens.ContainsKey(id))
            _tokens.Remove(_tokens.MinBy(pair => pair.Value.ExpiresAt).Key);
        _tokens[id] = result;
    }

    internal static bool ValidKey(string key) =>
        key is { Length: 64 } && key.All(c => c is >= 'A' and <= 'F' or >= '0' and <= '9');

    internal static bool ValidSize(OAuthResult result) =>
        result.AccessToken is { Length: > 0 and <= 16_384 } &&
        result.Scopes is { Length: <= 4096 } && result.RefreshToken is null or { Length: <= 16_384 };
}
