namespace Super.Coordination.Activities;

/// <summary>
/// One connection to a coordination server, used by one activity run. The server decides who holds a
/// lease and when it ends. Later primitives add their operations here. See docs/coordination-stores.md.
/// Every member throws <see cref="CoordinationStoreException"/> when the server gives no answer within
/// seconds, so an outage never looks like contention.
/// </summary>
internal interface ICoordinationStore : IAsyncDisposable
{
    /// <summary>Connects unless that already happened. A slow connection must not use up the time of a lease.</summary>
    Task ConnectAsync(CancellationToken cancellation);

    /// <summary>Makes one attempt. Null means that other holders have every permit.</summary>
    Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation);
}

/// <summary>A key from <see cref="ResourceKey"/>, how many jobs may hold it and for how long.</summary>
internal sealed record LeaseRequest(string Key, int Permits, TimeSpan Duration);

/// <summary>A permit granted by the server.</summary>
internal interface ILease
{
    /// <summary>How long the server keeps the lease after the last request that it confirmed.</summary>
    TimeSpan Validity { get; }

    /// <summary>Pause between two confirmations.</summary>
    TimeSpan Interval { get; }

    /// <summary>Confirms and extends the lease. False when it is gone.</summary>
    Task<bool> RenewAsync(CancellationToken cancellation);

    /// <summary>Gives the permit back. False when it was gone already.</summary>
    Task<bool> ReleaseAsync(CancellationToken cancellation);
}
