using System.Data.Common;
using System.Net.Sockets;

namespace Super.Coordination.Activities;

/// <summary>
/// Claims in one PostgreSQL database. A lock is a claim as well. Advisory locks would belong to the session,
/// which a connection pooler such as PgBouncer can share between jobs.
/// </summary>
internal sealed class PostgresStore : DbStore
{
    private const string Until = "clock_timestamp() + CAST(@time AS double precision) * interval '1 millisecond'";

    // The conflict makes a second job wait for the first one and then look at the row that this one wrote.
    // now() and the values in "excluded" are older than that wait, so the time is read again after it.
    private static string Write(bool done) => $"""
        INSERT INTO super.coordination AS record (resource_key, owner, done, expires_at, outputs)
        VALUES (@key, @owner, {done}, {Until}, {(done ? "CAST(@outputs AS text)" : "NULL")})
        ON CONFLICT (resource_key) DO UPDATE
            SET owner = excluded.owner, done = excluded.done, expires_at = {Until}, outputs = excluded.outputs
            WHERE record.expires_at <= clock_timestamp()
        """;

    private static string WriteOrFind(bool done) => $"""
        WITH changed AS ({Write(done)} RETURNING 1)
        SELECT '1' FROM changed
        UNION ALL
        {Find} AND NOT EXISTS (SELECT 1 FROM changed)
        """;

    private const string Find = """
        SELECT CASE WHEN done THEN '3' || coalesce(outputs, '') ELSE '2' END
        FROM super.coordination WHERE resource_key = @key AND expires_at > clock_timestamp()
        """;

    /// <summary>
    /// The number of a holder whose row is missing or expired. The random order spreads the jobs that ask at
    /// the same moment.
    /// </summary>
    internal const string FindFree = """
        SELECT CAST(slot AS text) FROM generate_series(0, CAST(@slots AS int) - 1) AS slot
        WHERE NOT EXISTS (SELECT 1 FROM super.coordination
            WHERE resource_key = CAST(@key AS text) || ':' || CAST(slot AS text) AND expires_at > clock_timestamp())
        ORDER BY random() LIMIT 1
        """;

    private static readonly Dictionary<RecordOperation, string> All = new()
    {
        [RecordOperation.Claim] = WriteOrFind(done: false),
        [RecordOperation.Renew] = $"""
            UPDATE super.coordination SET expires_at = {Until}
            WHERE resource_key = @key AND owner = @owner AND NOT done AND expires_at > clock_timestamp() RETURNING '1'
            """,
        [RecordOperation.Complete] = Write(done: true) + " OR record.owner = excluded.owner RETURNING '1'",
        [RecordOperation.Release] =
            "DELETE FROM super.coordination WHERE resource_key = @key AND owner = @owner AND NOT done RETURNING '1'",
        [RecordOperation.Find] = Find,
        [RecordOperation.Mark] = WriteOrFind(done: true),
        [RecordOperation.Clear] = $"""
            WITH changed AS (
                DELETE FROM super.coordination WHERE resource_key = @key AND done AND expires_at > clock_timestamp() RETURNING 1)
            SELECT '1' FROM changed
            UNION ALL
            {Find} AND NOT done
            """
    };

    internal static IEnumerable<KeyValuePair<RecordOperation, string>> Statements => All;

    internal PostgresStore(string connection, DbProviderFactory? factory = null)
        : base("PostgreSQL", factory ?? SqlDriver.LoadPostgreSql(), connection, "Database", static settings =>
            // The reset is a session command, which PgBouncer cannot run for a shared session. Nothing here needs it.
            settings["No Reset On Close"] = true) { }

    public override async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
    {
        // A lock has one row and a semaphore has one per holder. If another job takes the free row first, look again.
        for (var tried = 0; tried < request.Permits; tried++)
        {
            var slot = "0";
            if (request.Permits > 1)
            {
                await ConnectAsync(cancellation).ConfigureAwait(false);
                if (await AskAsync(FindFree, cancellation, ("@key", request.Key), ("@slots", request.Permits)).ConfigureAwait(false)
                    is not { } free) return null;
                slot = free;
            }
            var claim = new Claim(this, $"{request.Key}:{slot}", request.Duration);
            sending?.Invoke();
            if ((await claim.TryAsync(cancellation).ConfigureAwait(false)).State == RecordState.Changed) return claim;
        }
        return null;
    }

    private protected override string GetStatement(RecordOperation operation) => All[operation];

    // 42P01 is an undefined table.
    private protected override (string? Code, bool NoTable) Explain(Exception ex) => ex switch
    {
        DbException { SqlState: { Length: > 0 } state } => ($"error {state}", state == "42P01"),
        _ when ex.GetBaseException() is var cause => (cause is SocketException socket ? $"{socket.SocketErrorCode}" : cause.GetType().Name, false),
        _ => default
    };
}
