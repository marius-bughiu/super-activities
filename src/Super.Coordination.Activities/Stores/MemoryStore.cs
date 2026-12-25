namespace Super.Coordination.Activities;

/// <summary>
/// Rate limits and circuits of one job in the memory of its process. It covers the operations that these
/// need. Locks between the steps of one job would not protect anything from other jobs.
/// </summary>
internal sealed class MemoryStore(Clock clock) : ICoordinationStore
{
    internal static readonly MemoryStore Shared = new(Clock.System);
    private readonly Dictionary<string, (string Owner, string? Outputs, long End)> _records = [];
    // The keys of all records, each once.
    private readonly Queue<string> _turns = new();

    /// <summary>Number of records, including expired ones that are not removed yet.</summary>
    internal int Count
    {
        get { lock (_records) return _records.Count; }
    }

    public Task ConnectAsync(CancellationToken cancellation) => Task.CompletedTask;

    public Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null) =>
        throw new NotSupportedException();

    public Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null)
    {
        lock (_records)
        {
            var now = (long)clock.Now.TotalMilliseconds;
            RemoveExpired(now);
            var live = _records.TryGetValue(request.Key, out var record) && record.End > now;
            return Task.FromResult(request.Operation switch
            {
                RecordOperation.Take => Take((live ? record.End : now) + (long)request.Time.TotalMilliseconds),
                RecordOperation.Read when live => new(RecordState.Done, $"{now}|{record.Owner}|{record.Outputs}"),
                RecordOperation.Read => new(RecordState.None, $"{now}"),
                RecordOperation.Swap when live && record.Owner != request.Previous => default,
                RecordOperation.Swap => Write(request.Owner, request.Outputs, now + (long)request.Time.TotalMilliseconds),
                _ => throw new NotSupportedException()
            });

            RecordAnswer Take(long full) => full - now > request.Limit.TotalMilliseconds
                ? new(RecordState.Claimed, $"{full - now}")
                : Write("", null, full) with { Outputs = $"{full - now}" };

            RecordAnswer Write(string owner, string? outputs, long end)
            {
                if (!_records.ContainsKey(request.Key)) _turns.Enqueue(request.Key);
                _records[request.Key] = (owner, outputs, end);
                return new(RecordState.Changed);
            }
        }
    }

    // Each operation adds one record at most and looks at two in turn. Its time therefore does not depend on the
    // number of records, and every expired one is found.
    private void RemoveExpired(long now)
    {
        for (var turn = Math.Min(2, _turns.Count); turn > 0; turn--)
        {
            var key = _turns.Dequeue();
            if (_records[key].End <= now) _records.Remove(key);
            else _turns.Enqueue(key);
        }
    }

    /// <summary>The state lasts as long as the job.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
