namespace Super.Coordination.Activities;

/// <summary>
/// Workflow extension that opens the stores of one workflow run. Tests supply their own to replace the
/// clock and the server.
/// </summary>
internal class CoordinationServices
{
    /// <summary>For hosts that load the activity without its default extensions.</summary>
    internal static readonly CoordinationServices Shared = new();

    internal virtual Clock Clock => Clock.System;

    /// <summary>State that only the steps of one job share.</summary>
    internal virtual ICoordinationStore Memory => MemoryStore.Shared;

    internal virtual ICoordinationStore Open(CoordinationProvider provider, string connection) => provider switch
    {
        CoordinationProvider.SqlServer => new SqlStore(connection),
        CoordinationProvider.PostgreSql => new PostgresStore(connection),
        CoordinationProvider.Redis => new RedisStore(connection),
        CoordinationProvider.AzureBlob => new BlobStore(connection),
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown coordination provider.")
    };
}
