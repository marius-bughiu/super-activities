namespace Super.Coordination.Activities;

/// <summary>
/// Lets <see cref="LeaseSession"/> wait for the claim on a step and renew it like a lock. The wait also ends
/// when another job has finished the step.
/// </summary>
internal sealed class StepClaims(ICoordinationStore store) : ICoordinationStore
{
    private Claim? _claim;

    public bool IsOver { get; private set; }

    /// <summary>Stored outputs of a finished step.</summary>
    internal string? Outputs { get; private set; }

    public Task ConnectAsync(CancellationToken cancellation) => store.ConnectAsync(cancellation);

    public async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
    {
        var claim = new Claim(this, request.Key, request.Duration);
        var answer = await claim.TryAsync(cancellation, sending).ConfigureAwait(false);
        (IsOver, Outputs) = (answer.State == RecordState.Done, answer.Outputs);
        return _claim = answer.State == RecordState.Changed ? claim : null;
    }

    public Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null) =>
        store.AskAsync(request, cancellation, sending);

    internal Task<bool> CompleteAsync(TimeSpan retention, string? outputs) => _claim!.CompleteAsync(retention, outputs);

    public ValueTask DisposeAsync() => store.DisposeAsync();
}
