using System.Data;
using System.Data.Common;

namespace Super.Coordination.Activities;

/// <summary>
/// Application locks in one SQL Server database. A lock belongs to its connection and ends with it, so a
/// stopped process frees the resource. There is no table to create and no clock to compare.
/// </summary>
internal sealed class SqlStore : ICoordinationStore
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

    private readonly DbProviderFactory _factory;
    private readonly string _settings;
    private DbConnection? _connection;

    internal SqlStore(string connection, DbProviderFactory? factory = null)
    {
        _factory = factory ?? SqlDriver.Load();
        var settings = _factory.CreateConnectionStringBuilder()!;
        try
        {
            settings.ConnectionString = connection;
            // A pool would keep the lock after a close. A silent reconnect would lose it without an error.
            settings["Pooling"] = false;
            settings["ConnectRetryCount"] = 0;
            settings["Enlist"] = false;
            // Replicas do not share their locks. ReadOnly could send two jobs to different ones.
            settings["ApplicationIntent"] = "ReadWrite";
            if (!settings.ShouldSerialize("Application Name")) settings["Application Name"] = "Super.Coordination.Activities";
            _settings = settings.ConnectionString;
        }
        // The parser quotes the part it could not read, which can be the password.
        catch (Exception) { throw new CoordinationStoreException("The SQL Server connection string is not valid."); }
        // A lock belongs to one database, and two logins can have different default databases.
        if (settings["Initial Catalog"] is not string { Length: > 0 })
            throw new CoordinationStoreException("The SQL Server connection string needs a database name. " +
                "All competing jobs must use the same one.");
    }

    private bool IsOpen => _connection?.State == ConnectionState.Open;

    public async Task ConnectAsync(CancellationToken cancellation)
    {
        if (IsOpen) return;
        await DisposeAsync().ConfigureAwait(false);
        _connection = _factory.CreateConnection()!;
        try
        {
            _connection.ConnectionString = _settings;
            await _connection.OpenAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) { throw Failure(ex, cancellation); }
    }

    public async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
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

    private async Task<string?> AskAsync(string sql, CancellationToken cancellation, params (string Name, object Value)[] values)
    {
        try
        {
            await using var command = _connection!.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 5;
            foreach (var (name, value) in values)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;
        }
        catch (Exception ex) { throw Failure(ex, cancellation); }
    }

    private static Exception Failure(Exception ex, CancellationToken cancellation)
    {
        // The driver reports a canceled request as an ordinary error.
        if (cancellation.IsCancellationRequested) return new OperationCanceledException(cancellation);
        // Driver messages can name the server, the database and the login. The number identifies the cause.
        return new CoordinationStoreException(ex.GetType().GetProperty("Number")?.GetValue(ex) is int number
            ? $"The SQL Server request failed (error {number})."
            : $"The SQL Server request failed ({ex.GetType().Name}).");
    }

    public ValueTask DisposeAsync() => _connection?.DisposeAsync() ?? ValueTask.CompletedTask;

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
