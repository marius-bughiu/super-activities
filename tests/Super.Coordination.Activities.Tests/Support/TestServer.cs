namespace Super.Coordination.Activities.Tests;

/// <summary>Coordination server in memory. All jobs that use the same instance compete with each other.</summary>
internal sealed class TestServer(Clock? clock = null)
{
    private readonly Dictionary<string, Dictionary<TestLease, TimeSpan>> _keys = [];
    private int _open;
    private Records? _records;
    private MemoryStore? _memory;

    /// <summary>State that the activities keep without a server.</summary>
    internal MemoryStore Memory => _memory ??= new(Clock);

    /// <summary>Claims and results of steps. Their claims last as long as the locks here.</summary>
    internal Records Records => _records ??= new(Clock);

    internal Clock Clock { get; } = clock ?? Clock.System;
    internal TimeSpan Validity { get; set; } = TimeSpan.FromSeconds(30);
    internal TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(10);

    // Each hook runs before the server handles the request. It can throw, block or change the state.
    internal Func<CancellationToken, Task> Connecting { get; set; } = _ => Task.CompletedTask;
    internal Func<CancellationToken, Task> Acquiring { get; set; } = _ => Task.CompletedTask;
    internal Func<CancellationToken, Task> Renewing { get; set; } = _ => Task.CompletedTask;
    internal Func<CancellationToken, Task> Releasing { get; set; } = _ => Task.CompletedTask;
    internal Func<RecordRequest, Task> Asking { get; set; } = _ => Task.CompletedTask;

    internal int Attempts, Renewals, Releases;
    internal List<LeaseRequest> Requests { get; } = [];
    internal List<(CoordinationProvider Provider, string Connection)> Opened { get; } = [];
    internal bool AllClosed => Volatile.Read(ref _open) == 0;

    internal int Holders
    {
        get { lock (_keys) return _keys.Values.Sum(holders => holders.Count(holder => holder.Value > Clock.Now)); }
    }

    /// <summary>Forgets every holder, like a restarted server.</summary>
    internal void Restart()
    {
        lock (_keys) _keys.Clear();
    }

    /// <summary>Lets another job take the lock that a test needs to be busy.</summary>
    internal async Task<LeaseSession> Hold(string primitive, string name, int permits = 1)
    {
        var session = Session(ResourceKey.Create(primitive, name), permits);
        if (!await session.AcquireAsync(TimeSpan.Zero, default)) throw new InvalidOperationException("Already held.");
        return session;
    }

    internal LeaseSession Session(string key = "super:lock:0123456789abcdef", int permits = 1) =>
        new(Open, new LeaseRequest(key, permits, Validity), Clock);

    internal ICoordinationStore Open()
    {
        Interlocked.Increment(ref _open);
        return new TestStore(this);
    }

    private sealed class TestStore(TestServer server) : ICoordinationStore
    {
        public Task ConnectAsync(CancellationToken cancellation) => server.Connecting(cancellation);

        public async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending)
        {
            Interlocked.Increment(ref server.Attempts);
            await server.Acquiring(cancellation);
            lock (server._keys)
            {
                server.Requests.Add(request);
                if (!server._keys.TryGetValue(request.Key, out var holders)) server._keys.Add(request.Key, holders = []);
                foreach (var expired in holders.Where(holder => holder.Value <= server.Clock.Now).ToList())
                    holders.Remove(expired.Key);
                if (holders.Count >= request.Permits) return null;
                var lease = new TestLease(server, request.Key);
                holders.Add(lease, server.Clock.Now + server.Validity);
                return lease;
            }
        }

        public async Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null)
        {
            await server.Asking(request);
            return server.Records.Ask(request);
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref server._open);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestLease(TestServer server, string key) : ILease
    {
        public TimeSpan Validity => server.Validity;
        public TimeSpan Interval => server.Interval;

        public async Task<bool> RenewAsync(CancellationToken cancellation)
        {
            Interlocked.Increment(ref server.Renewals);
            await server.Renewing(cancellation);
            lock (server._keys)
            {
                if (!server._keys.TryGetValue(key, out var holders) || !holders.TryGetValue(this, out var end) ||
                    end <= server.Clock.Now) return false;
                holders[this] = server.Clock.Now + server.Validity;
                return true;
            }
        }

        public async Task<bool> ReleaseAsync(CancellationToken cancellation)
        {
            Interlocked.Increment(ref server.Releases);
            await server.Releasing(cancellation);
            lock (server._keys) return server._keys.TryGetValue(key, out var holders) && holders.Remove(this);
        }
    }
}

internal sealed class TestServices(TestServer server) : CoordinationServices
{
    internal override Clock Clock => server.Clock;
    internal override ICoordinationStore Memory => server.Memory;

    internal override ICoordinationStore Open(CoordinationProvider provider, string connection)
    {
        lock (server.Opened) server.Opened.Add((provider, connection));
        return server.Open();
    }
}

/// <summary>
/// A robot with its own services and its own connection to Redis. Several of them share nothing but the server
/// and the simulated time.
/// </summary>
internal sealed class RedisServices(FakeRedis redis, Clock clock) : CoordinationServices
{
    private readonly IdleRedisConnections _connections = new(TimeSpan.FromMinutes(1), 4);
    internal override Clock Clock => clock;
    internal override ICoordinationStore Open(CoordinationProvider provider, string connection) =>
        new RedisStore(redis.Connection, _connections);
}
