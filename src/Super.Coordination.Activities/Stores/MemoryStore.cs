namespace Super.Coordination.Activities;

/// <summary>
/// Rate limits and circuits of one job in the memory of its process. It covers the operations that these
/// need. Locks between the steps of one job would not protect anything from other jobs.
/// </summary>
internal sealed class MemoryStore(Clock clock) : ICoordinationStore
{
    internal static readonly MemoryStore Shared = new(Clock.System);
    private readonly Dictionary<string, (string Owner, string? Outputs, long End)> _records = [];

    public Task ConnectAsync(CancellationToken cancellation) => Task.CompletedTask;

    public Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null) =>
        throw new NotSupportedException();

    public Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null)
    {
        lock (_records)
        {
            var now = (long)clock.Now.TotalMilliseconds;
            foreach (var (expired, _) in _records.Where(record => record.Value.End <= now).ToList()) _records.Remove(expired);
            var live = _records.TryGetValue(request.Key, out var record);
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
                _records[request.Key] = (owner, outputs, end);
                return new(RecordState.Changed);
            }
        }
    }

    /// <summary>The state lasts as long as the job.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
