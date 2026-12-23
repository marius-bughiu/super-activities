namespace Super.Coordination.Activities;

/// <summary>
/// A claim on one record, kept like a lock. Its random owner makes sure that a job never changes the claim
/// of the job that took over from it.
/// </summary>
internal sealed class Claim(ICoordinationStore store, string key, TimeSpan duration) : ILease
{
    private static readonly TimeSpan CleanupLimit = TimeSpan.FromSeconds(2);
    private readonly string _owner = Guid.NewGuid().ToString("N");

    public TimeSpan Validity => duration;
    public TimeSpan Interval => duration / 3;

    internal async Task<RecordAnswer> TryAsync(CancellationToken cancellation, Action? sending = null)
    {
        try { return await store.AskAsync(new(RecordOperation.Claim, key, _owner, duration), cancellation, sending).ConfigureAwait(false); }
        catch
        {
            // The server may have made the claim without telling us. Do not leave it to its expiry.
            using var limit = new CancellationTokenSource(CleanupLimit);
            try { await ReleaseAsync(limit.Token).ConfigureAwait(false); }
            catch (Exception) { }
            throw;
        }
    }

    public Task<bool> RenewAsync(CancellationToken cancellation) =>
        ChangeAsync(new(RecordOperation.Renew, key, _owner, duration), cancellation);

    public Task<bool> ReleaseAsync(CancellationToken cancellation) =>
        ChangeAsync(new(RecordOperation.Release, key, _owner), cancellation);

    /// <summary>Stores the result. False when another job has the step. A repeated request gets the same answer.</summary>
    internal Task<bool> CompleteAsync(TimeSpan retention, string? outputs) =>
        ChangeAsync(new(RecordOperation.Complete, key, _owner, retention, outputs), CancellationToken.None);

    private async Task<bool> ChangeAsync(RecordRequest request, CancellationToken cancellation) =>
        (await store.AskAsync(request, cancellation).ConfigureAwait(false)).State == RecordState.Changed;
}
