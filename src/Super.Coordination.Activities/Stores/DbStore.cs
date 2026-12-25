using System.Data;
using System.Data.Common;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>
/// One connection to a relational database through the driver of the project. Claims and results are rows of
/// the table super.coordination, which an administrator creates with a script from the Schema folder.
/// </summary>
internal abstract class DbStore : ICoordinationStore
{
    private readonly string _server;
    private readonly DbProviderFactory _factory;
    private readonly string _settings;
    private DbConnection? _connection;

    /// <param name="server">Name for error messages.</param>
    /// <param name="factory">Driver of the project.</param>
    /// <param name="connection">Connection string from the workflow.</param>
    /// <param name="database">Setting with the database name.</param>
    /// <param name="change">Applies the settings that the statements rely on.</param>
    protected DbStore(string server, DbProviderFactory factory, string connection, string database,
        Action<DbConnectionStringBuilder> change)
    {
        (_server, _factory) = (server, factory);
        var settings = factory.CreateConnectionStringBuilder()!;
        try
        {
            settings.ConnectionString = connection;
            // A transaction around the scope must not take back a claim or a result.
            settings["Enlist"] = false;
            change(settings);
            if (!settings.ShouldSerialize("Application Name")) settings["Application Name"] = "Super.Coordination.Activities";
            _settings = settings.ConnectionString;
        }
        // The parser quotes the part it could not read, which can be the password.
        catch (Exception) { throw new CoordinationStoreException($"The {server} connection string is not valid."); }
        // Locks and records belong to one database, and two logins can have different default databases.
        if (settings[database] is not string { Length: > 0 })
            throw new CoordinationStoreException($"The {server} connection string needs a database name. " +
                "All competing jobs must use the same one.");
    }

    private protected bool IsOpen => _connection?.State == ConnectionState.Open;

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

    public abstract Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null);

    /// <summary>
    /// The statement for one operation. It may use @key, @owner, @previous, @outputs, and @time and @limit in
    /// milliseconds. It returns one text for <see cref="RecordAnswer.Parse"/>.
    /// </summary>
    private protected abstract string GetStatement(RecordOperation operation);

    public async Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null)
    {
        // A record belongs to no session, so a new connection can continue after a broken one.
        await ConnectAsync(cancellation).ConfigureAwait(false);
        var sql = GetStatement(request.Operation);
        (string Name, object? Value)[] values =
        [
            ("@key", request.Key), ("@owner", request.Owner), ("@time", (long)request.Time.TotalMilliseconds), ("@outputs", request.Outputs),
            ("@limit", (long)request.Limit.TotalMilliseconds), ("@previous", request.Previous)
        ];
        values = [.. values.Where(value => sql.Contains(value.Name))];
        // PostgreSQL decides on the newest row but reads older ones. A row that another job wrote in this
        // moment is then missing in the answer, and the next statement finds it. A rate limit can need more
        // than two when other jobs take each permit that becomes free in between.
        var attempts = request.Operation switch
        {
            RecordOperation.Claim or RecordOperation.Mark => 2,
            RecordOperation.Take => 20,
            _ => 1
        };
        string? answer = null;
        while (answer is null && attempts-- > 0)
        {
            sending?.Invoke();
            answer = await AskAsync(sql, cancellation, values).ConfigureAwait(false);
        }
        return RecordAnswer.Parse(answer);
    }

    private protected async Task<string?> AskAsync(string sql, CancellationToken cancellation, params (string Name, object? Value)[] values)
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
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;
        }
        catch (Exception ex) { throw Failure(ex, cancellation); }
    }

    /// <summary>The number or code that identifies the cause, and whether it says that the table is missing.</summary>
    private protected abstract (string? Code, bool NoTable) Explain(Exception ex);

    private Exception Failure(Exception ex, CancellationToken cancellation)
    {
        // The driver reports a canceled request as an ordinary error.
        if (cancellation.IsCancellationRequested) return new OperationCanceledException(cancellation);
        if (NativePackage.IsMissing(ex))
            return new CoordinationStoreException($"The {_server} driver could not load its native library for {NativePackage.Rid}. " +
                "Restore the packages of this project.");
        var (code, noTable) = Explain(ex);
        // Driver messages can name the server, the database and the login.
        return new CoordinationStoreException(noTable
            ? $"The table super.coordination is missing in this {_server} database. Let an administrator run the schema script of this package."
            : $"The {_server} request failed ({code ?? ex.GetType().Name}).");
    }

    public ValueTask DisposeAsync() => _connection?.DisposeAsync() ?? ValueTask.CompletedTask;
}
