namespace Super.Coordination.Activities;

/// <summary>
/// One connection to a coordination server, used by one activity run. The server decides who holds a
/// lease and when it ends. Every key comes from <see cref="ResourceKey"/>. See docs/coordination-stores.md.
/// Every member throws <see cref="CoordinationStoreException"/> when the server gives no answer within
/// seconds, so an outage never looks like contention.
/// </summary>
internal interface ICoordinationStore : IAsyncDisposable
{
    /// <summary>Connects unless that already happened. A slow connection must not use up the time of a lease.</summary>
    Task ConnectAsync(CancellationToken cancellation);

    /// <summary>
    /// Makes one attempt. Null means that other holders have every permit. The time of the lease counts from
    /// this call. A store that sends several requests calls <paramref name="sending"/> before each one that
    /// can grant the permit, and the time counts from the last of these calls.
    /// </summary>
    Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null);

    /// <summary>True when nobody needs a permit any more. Waiting for one then ends.</summary>
    bool IsOver => false;

    /// <summary>
    /// Reads or changes one record in one atomic step, on the server's clock. <paramref name="sending"/> has the
    /// same meaning as for a permit, because a claim counts its time from the request that made it.
    /// </summary>
    Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null);
}

/// <summary>A key from <see cref="ResourceKey"/>, how many jobs may hold it and for how long.</summary>
internal sealed record LeaseRequest(string Key, int Permits, TimeSpan Duration);

/// <summary>A permit granted by the server.</summary>
internal interface ILease
{
    /// <summary>How long the server keeps the lease after the last request that it confirmed.</summary>
    TimeSpan Validity { get; }

    /// <summary>Time from one confirmed request to the next one.</summary>
    TimeSpan Interval { get; }

    /// <summary>Confirms and extends the lease. False when it is gone.</summary>
    Task<bool> RenewAsync(CancellationToken cancellation);

    /// <summary>Gives the permit back. False when it was gone already.</summary>
    Task<bool> ReleaseAsync(CancellationToken cancellation);
}
