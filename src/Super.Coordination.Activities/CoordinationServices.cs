namespace Super.Coordination.Activities;

/// <summary>
/// Workflow extension that opens the stores of one workflow run and closes the locks which that run leaves
/// behind. Tests supply their own to replace the clock and the server.
/// </summary>
internal class CoordinationServices : IDisposable
{
    /// <summary>For hosts that load the activity without its default extensions.</summary>
    internal static readonly CoordinationServices Shared = new();
    private readonly List<LeaseSession> _kept = [];

    internal virtual Clock Clock => Clock.System;

    internal virtual ICoordinationStore Open(CoordinationProvider provider, string connection) => provider switch
    {
        CoordinationProvider.SqlServer => new SqlStore(connection),
        CoordinationProvider.Redis => new RedisStore(connection),
        CoordinationProvider.AzureBlob => new BlobStore(connection),
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown coordination provider.")
    };

    /// <summary>Remembers a lock from Acquire Lock. A workflow without Release Lock would renew it until the process ends.</summary>
    internal void Keep(LeaseSession session)
    {
        lock (_kept)
        {
            _kept.RemoveAll(static kept => kept.IsClosed);
            _kept.Add(session);
        }
    }

    /// <summary>The host calls this at the end of the workflow run.</summary>
    public void Dispose()
    {
        lock (_kept)
        {
            foreach (var session in _kept) session.CloseAsync().Forget();
            _kept.Clear();
        }
    }
}
