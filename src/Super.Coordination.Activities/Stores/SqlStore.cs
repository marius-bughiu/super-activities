using System.Data.Common;

namespace Super.Coordination.Activities;

/// <summary>
/// Application locks in one SQL Server database. A lock belongs to its connection and ends with it, so a
/// stopped process frees the resource and locks need no table. Claims on steps do, see <see cref="DbStore"/>.
/// </summary>
internal sealed class SqlStore : DbStore
{
    private const string Held = "Exclusive";

    // A lock has one slot and a semaphore has one per holder. The random first slot spreads the holders.
    private const string Acquire = """
        DECLARE @tried int = 0, @result int = -1, @name nvarchar(255);
        WHILE @tried < @slots AND @result = -1
        BEGIN
            SET @name = CONCAT(@key, N':', (@first + @tried) % @slots);
            EXEC @result = sys.sp_getapplock @Resource = @name, @LockMode = N'Exclusive', @LockOwner = N'Session',
                @LockTimeout = 0, @DbPrincipal = N'public';
            SET @tried += 1;
        END;
        SELECT CASE WHEN @result >= 0 THEN @name WHEN @result = -1 THEN N'' END;
        """;

    private const string Check = "SELECT APPLOCK_MODE(N'public', @name, N'Session');";

    private const string Release = """
        IF APPLOCK_MODE(N'public', @name, N'Session') = N'Exclusive'
        BEGIN
            EXEC sys.sp_releaseapplock @Resource = @name, @LockOwner = N'Session', @DbPrincipal = N'public';
            SELECT N'Exclusive';
        END;
        """;

    internal SqlStore(string connection, DbProviderFactory? factory = null)
        : base("SQL Server", factory ?? SqlDriver.LoadSqlServer(), connection, "Initial Catalog", static settings =>
        {
            // A pool would keep the lock after a close. A silent reconnect would lose it without an error.
            settings["Pooling"] = false;
            settings["ConnectRetryCount"] = 0;
            // Replicas do not share their locks. ReadOnly could send two jobs to different ones.
            settings["ApplicationIntent"] = "ReadWrite";
        }) { }

    public override async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
    {
        try
        {
            var name = await AskAsync(Acquire, cancellation, ("@key", request.Key), ("@slots", request.Permits),
                ("@first", Random.Shared.Next(request.Permits))).ConfigureAwait(false);
            return name switch
            {
                null => throw new CoordinationStoreException("SQL Server refused the application lock."),
                "" => null,
                _ => new SqlLease(this, name)
            };
        }
        catch
        {
            // The server may have granted a lock without telling us. It ends with the connection.
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private protected override string GetStatement(RecordOperation operation) => SqlRecords.Get(operation);

    // Error 208 is an invalid object name.
    private protected override (string? Code, bool NoTable) Explain(Exception ex) =>
        ex.GetType().GetProperty("Number")?.GetValue(ex) is int number ? ($"error {number}", number == 208) : default;

    private sealed class SqlLease(SqlStore store, string name) : ILease
    {
        // The server keeps a silent connection for about 30 seconds. Give up well before that.
        public TimeSpan Validity => TimeSpan.FromSeconds(15);

        // An administrator can end the session at any time. The next check notices it.
        public TimeSpan Interval => TimeSpan.FromSeconds(3);

        public Task<bool> RenewAsync(CancellationToken cancellation) => AskAsync(Check, cancellation);
        public Task<bool> ReleaseAsync(CancellationToken cancellation) => AskAsync(Release, cancellation);

        private async Task<bool> AskAsync(string sql, CancellationToken cancellation)
        {
            // A new connection would not hold the lock.
            if (!store.IsOpen) return false;
            try { return await store.AskAsync(sql, cancellation, ("@name", name)).ConfigureAwait(false) == Held; }
            catch (CoordinationStoreException) when (!store.IsOpen) { return false; }
        }
    }
}
