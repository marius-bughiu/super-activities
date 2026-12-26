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

    // When all permits of a rate limit are free again after one more was taken. An expired row means now.
    private const string Full = "greatest(record.expires_at, clock_timestamp()) + CAST(@time AS double precision) * interval '1 millisecond'";
    private const string Latest = "clock_timestamp() + CAST(@limit AS double precision) * interval '1 millisecond'";
    private const string Stamp = "CAST(CAST(floor(extract(epoch FROM clock_timestamp()) * 1000) AS bigint) AS text)";

    // Rounded up, so that no job starts too early.
    private static string Left(string end) => $"CAST(CAST(ceil(extract(epoch FROM {end} - clock_timestamp()) * 1000) AS bigint) AS text)";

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
            """,
        // The second part reads the row as it was before the wait for other jobs. A refusal can only come from a
        // row that is too far ahead, so an older one gives no answer and the next statement reads the newest.
        [RecordOperation.Take] = $"""
            WITH changed AS (
                INSERT INTO super.coordination AS record (resource_key, owner, done, expires_at)
                VALUES (@key, '', false, {Until})
                ON CONFLICT (resource_key) DO UPDATE SET expires_at = {Full}
                    WHERE {Full} <= {Latest}
                RETURNING {Left("record.expires_at")} AS ahead)
            SELECT '1' || ahead FROM changed
            UNION ALL
            SELECT '2' || {Left(Full)} FROM super.coordination AS record
            WHERE resource_key = @key AND {Full} > {Latest} AND NOT EXISTS (SELECT 1 FROM changed)
            """,
        [RecordOperation.Read] = $"""
            SELECT coalesce('3' || {Stamp} || '|' || (SELECT owner || '|' || coalesce(outputs, '')
                FROM super.coordination WHERE resource_key = @key AND expires_at > clock_timestamp()), '0' || {Stamp})
            """,
        [RecordOperation.Swap] = Write(done: true) + " OR record.owner = @previous RETURNING '1'"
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
            if ((await claim.TryAsync(cancellation, sending).ConfigureAwait(false)).State == RecordState.Changed) return claim;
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
