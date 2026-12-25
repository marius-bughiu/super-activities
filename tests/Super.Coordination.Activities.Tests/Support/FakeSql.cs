using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// SQL Server or PostgreSQL in memory behind the ADO.NET classes. It understands the statements of the two
/// stores and frees the application locks of a closed connection. BackendTests run the statements on real servers.
/// </summary>
internal sealed class FakeSql(DbProviderFactory? driver = null) : DbProviderFactory
{
    private readonly Dictionary<string, Connection> _locks = [];

    // Each hook runs before the server handles the request. It can throw, block or change the state.
    internal Func<CancellationToken, Task> Opening { get; set; } = _ => Task.CompletedTask;
    internal Func<CancellationToken, Task> Executing { get; set; } = _ => Task.CompletedTask;
    internal bool Refuse { get; set; }
    internal Records Records { get; init; } = new(Clock.System);

    /// <summary>Answers that get lost, although the server has handled the request.</summary>
    internal int Lost { get; set; }

    /// <summary>True when a statement does not see the newest row, as can happen in PostgreSQL.</summary>
    internal Func<bool> Hidden { get; set; } = () => false;

    /// <summary>Ends the connections without freeing anything, like a firewall.</summary>
    internal void Disconnect() => _connections.ToList().ForEach(connection => connection.Close());

    private readonly List<Connection> _connections = [];
    internal List<string> ConnectionStrings { get; } = [];
    internal IReadOnlyCollection<string> Locks => _locks.Keys;
    internal int Open { get; private set; }

    /// <summary>Ends every session, like an administrator or a restart.</summary>
    internal void Kill()
    {
        foreach (var connection in _locks.Values.ToList()) connection.Close();
    }

    public override DbConnection CreateConnection() => new Connection(this);
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() =>
        driver?.CreateConnectionStringBuilder() ?? new SqlConnectionStringBuilder();

    private string? Answer(Connection connection, string sql, DbParameterCollection values)
    {
        object Value(string name) => values[name].Value!;
        if (sql.Contains("sp_getapplock"))
        {
            if (Refuse) return null;
            var slots = (int)Value("@slots");
            return Enumerable.Range((int)Value("@first"), slots).Select(slot => $"{Value("@key")}:{slot % slots}")
                .FirstOrDefault(slot => _locks.TryAdd(slot, connection), "");
        }
        if (sql == PostgresStore.FindFree)
            return Enumerable.Range(0, (int)Value("@slots")).OrderBy(_ => Random.Shared.Next())
                .Where(slot => Records.Ask(new(RecordOperation.Find, $"{Value("@key")}:{slot}")).State == RecordState.None)
                .Select(slot => $"{slot}").FirstOrDefault();
        foreach (var (operation, _) in SqlRecords.Statements.Concat(PostgresStore.Statements).Where(one => one.Value == sql))
        {
            if (Hidden()) return null;
            object? Given(string name) => values.Contains(name) ? values[name].Value : null;
            var (state, outputs) = Records.Ask(new(operation, (string)Value("@key"), Given("@owner") as string ?? "",
                TimeSpan.FromMilliseconds(Given("@time") as long? ?? 0), Given("@outputs") as string,
                TimeSpan.FromMilliseconds(Given("@limit") as long? ?? 0), Given("@previous") as string ?? ""));
            if (Lost > 0)
            {
                Lost--;
                throw new TimeoutException();
            }
            return state == RecordState.None && outputs is null && driver is not null ? null : $"{(int)state}{outputs}";
        }
        var name = (string)Value("@name");
        var held = _locks.TryGetValue(name, out var owner) && owner == connection;
        if (!sql.Contains("sp_releaseapplock")) return held ? "Exclusive" : "NoLock";
        if (!held) return null;
        _locks.Remove(name);
        return "Exclusive";
    }

    private sealed class Connection(FakeSql server) : DbConnection
    {
        private ConnectionState _state;
        public override ConnectionState State => _state;
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new Command(server, this);
        public override void Open() => throw new NotSupportedException();

        public override async Task OpenAsync(CancellationToken cancellation)
        {
            lock (server._connections) server.ConnectionStrings.Add(ConnectionString);
            await server.Opening(cancellation);
            _state = ConnectionState.Open;
            lock (server._connections)
            {
                server._connections.Add(this);
                server.Open++;
            }
        }

        public override void Close()
        {
            lock (server._connections)
            {
                if (_state == ConnectionState.Open) server.Open--;
                _state = ConnectionState.Closed;
                server._connections.Remove(this);
            }
            foreach (var name in server._locks.Where(held => held.Value == this).Select(held => held.Key).ToList())
                server._locks.Remove(name);
        }

        protected override void Dispose(bool disposing) => Close();
    }

    private sealed class Command(FakeSql server, Connection connection) : DbCommand
    {
        private readonly SqlCommand _parameters = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters.Parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new SqlParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();

        public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellation)
        {
            await server.Executing(cancellation);
            if (connection.State != ConnectionState.Open) throw new InvalidOperationException("The connection is closed.");
            return (object?)server.Answer(connection, CommandText, DbParameterCollection) ?? DBNull.Value;
        }
    }
}
