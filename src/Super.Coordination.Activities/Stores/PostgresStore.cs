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
    // now() would be the start of the statement, before that wait.
    private static string Write(bool done) => $"""
        WITH changed AS (
            INSERT INTO super.coordination AS record (resource_key, owner, done, expires_at, outputs)
            VALUES (@key, @owner, {done}, {Until}, {(done ? "CAST(@outputs AS text)" : "NULL")})
            ON CONFLICT (resource_key) DO UPDATE
                SET owner = excluded.owner, done = excluded.done, expires_at = excluded.expires_at, outputs = excluded.outputs
                WHERE record.expires_at <= clock_timestamp()
            RETURNING 1)
        SELECT '1' FROM changed
        UNION ALL
        {Find} AND NOT EXISTS (SELECT 1 FROM changed)
        """;

    private const string Find = """
        SELECT CASE WHEN done THEN '3' || coalesce(outputs, '') ELSE '2' END
        FROM super.coordination WHERE resource_key = @key AND expires_at > clock_timestamp()
        """;

    private static readonly Dictionary<RecordOperation, string> All = new()
    {
        [RecordOperation.Claim] = Write(done: false),
        [RecordOperation.Renew] = $"""
            UPDATE super.coordination SET expires_at = {Until}
            WHERE resource_key = @key AND owner = @owner AND NOT done AND expires_at > clock_timestamp() RETURNING '1'
            """,
        // An expired claim that nobody replaced still has its owner. No other job can have entered then.
        [RecordOperation.Complete] = $"""
            UPDATE super.coordination SET done = true, expires_at = {Until}, outputs = CAST(@outputs AS text)
            WHERE resource_key = @key AND owner = @owner RETURNING '1'
            """,
        [RecordOperation.Release] =
            "DELETE FROM super.coordination WHERE resource_key = @key AND owner = @owner AND NOT done RETURNING '1'",
        [RecordOperation.Find] = Find,
        [RecordOperation.Mark] = Write(done: true),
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
        // A lock has one row and a semaphore has one per holder. The random first row spreads the holders.
        var first = Random.Shared.Next(request.Permits);
        for (var tried = 0; tried < request.Permits; tried++)
        {
            var claim = new Claim(this, $"{request.Key}:{(first + tried) % request.Permits}", request.Duration);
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
