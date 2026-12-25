using System.Globalization;
using System.Text.RegularExpressions;
using StackExchange.Redis;

namespace Super.Coordination.Activities;

/// <summary>
/// Leases in one Redis or Valkey primary. Each resource is a sorted set of random holder IDs scored by
/// their expiry. Each step or circuit is a hash that expires, and each rate
/// limit a number. Scripts use the server's clock, so the clocks of the
/// robots do not matter.
/// </summary>
internal sealed class RedisStore : ICoordinationStore
{
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(1);

    // Milliseconds stay exact in the double that Redis uses for scores and Lua for numbers.
    private const string Now = """
        local time = redis.call('TIME')
        local now = time[1] * 1000 + math.floor(time[2] / 1000)

        """;

    // Holders can use different durations. Keep the set until the last of them expires.
    private const string Store = """
        redis.call('ZADD', KEYS[1], now + ARGV[2], ARGV[1])
        if redis.call('PTTL', KEYS[1]) < tonumber(ARGV[2]) then redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        return 1
        """;

    private const string Acquire = Now + """
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now)
        if redis.call('ZCARD', KEYS[1]) >= tonumber(ARGV[3]) then return 0 end

        """ + Store;

    private const string Renew = Now + """
        local expiry = redis.call('ZSCORE', KEYS[1], ARGV[1])
        if not expiry or tonumber(expiry) <= now then return 0 end

        """ + Store;

    // An expired holder that nobody replaced is still listed. No other job can have entered then.
    private const string Release = "return redis.call('ZREM', KEYS[1], ARGV[1])";

    private const string Read = """
        local record = redis.call('HMGET', KEYS[1], 'owner', 'done', 'outputs')
        local owner, done, outputs = record[1], record[2], record[3]

        """;

    private const string Busy = """
        if done then return '3' .. (outputs or '') end
        if owner then return '2' end

        """;

    private const string Expire = """
        redis.call('PEXPIRE', KEYS[1], ARGV[2])
        return '1'
        """;

    private const string Finish = """
        redis.call('HSET', KEYS[1], 'owner', ARGV[1], 'done', '1')
        if ARGV[3] ~= '' then redis.call('HSET', KEYS[1], 'outputs', ARGV[3]) end

        """ + Expire;

    // The hash disappears by itself when a claim or a result expires.
    private static readonly Dictionary<RecordOperation, string> Records = new()
    {
        [RecordOperation.Claim] = Read + Busy + "redis.call('HSET', KEYS[1], 'owner', ARGV[1])\n" + Expire,
        [RecordOperation.Renew] = Read + "if done or owner ~= ARGV[1] then return '0' end\n" + Expire,
        [RecordOperation.Complete] = Read + "if owner and owner ~= ARGV[1] then return '0' end\n" + Finish,
        [RecordOperation.Release] = Read + """
            if done or owner ~= ARGV[1] then return '0' end
            redis.call('DEL', KEYS[1])
            return '1'
            """,
        [RecordOperation.Find] = Read + Busy + "return '0'",
        [RecordOperation.Mark] = Read + Busy + Finish,
        [RecordOperation.Clear] = Read + """
            if not owner then return '0' end
            if not done then return '2' end
            redis.call('DEL', KEYS[1])
            return '1'
            """,
        // A rate limit is one number, the time when all its permits are free again.
        [RecordOperation.Take] = Now + """
            local full = math.max(tonumber(redis.call('GET', KEYS[1]) or now), now) + ARGV[2]
            local left = string.format('%.0f', full - now)
            if full - now > tonumber(ARGV[4]) then return '2' .. left end
            redis.call('SET', KEYS[1], string.format('%.0f', full), 'PX', left)
            return '1' .. left
            """,
        [RecordOperation.Read] = Now + Read + """
            local stamp = string.format('%.0f', now)
            if not owner then return '0' .. stamp end
            return '3' .. stamp .. '|' .. owner .. '|' .. outputs
            """,
        [RecordOperation.Swap] = Read + "if owner and owner ~= ARGV[5] then return '0' end\n" + Finish
    };

    internal static IEnumerable<KeyValuePair<RecordOperation, string>> Statements => Records;

    private readonly string _settings;
    private readonly ConfigurationOptions _options;
    private readonly IdleRedisConnections _idle;
    private ConnectionMultiplexer? _connection;
    private volatile bool _failed;

    internal RedisStore(string connection, IdleRedisConnections? idle = null)
    {
        _settings = connection;
        _idle = idle ?? IdleRedisConnections.Shared;
        try { _options = ConfigurationOptions.Parse(connection); }
        // The parser quotes the part it could not read, which can be the password.
        catch (Exception) { _options = new(); }
        if (_options.EndPoints.Count == 0) throw new CoordinationStoreException("The Redis connection string is not valid.");
        // The default client name is the machine name.
        _options.ClientName ??= "Super.Coordination.Activities";
        _options.AbortOnConnectFail = true;
        // A request that waits for a new connection could take a permit long after the job gave up.
        _options.BacklogPolicy = BacklogPolicy.FailFast;
    }

    public async Task ConnectAsync(CancellationToken cancellation)
    {
        if (_connection is not null || await ReuseAsync(cancellation).ConfigureAwait(false)) return;
        var connecting = ConnectionMultiplexer.ConnectAsync(_options);
        try { _connection = await connecting.WaitAsync(ConnectLimit, cancellation).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // Close a connection that arrives after the wait has ended.
            _ = connecting.ContinueWith(static late =>
            {
                if (late.IsCompletedSuccessfully) late.Result.Dispose();
                else _ = late.Exception;
            }, TaskScheduler.Default);
            throw Failure(ex, cancellation);
        }
    }

    private async Task<bool> ReuseAsync(CancellationToken cancellation)
    {
        if (_idle.Take(_settings) is not { } idle) return false;
        try
        {
            // It can have broken since its last use, or its server can have become a replica.
            await idle.GetDatabase().PingAsync(CommandFlags.DemandMaster).WaitAsync(CheckLimit, cancellation).ConfigureAwait(false);
            _connection = idle;
            return true;
        }
        catch (Exception)
        {
            idle.DisposeAsync().AsTask().Forget();
            cancellation.ThrowIfCancellationRequested();
            return false;
        }
    }

    public async Task<ILease?> TryAcquireAsync(LeaseRequest request, CancellationToken cancellation, Action? sending = null)
    {
        var lease = new RedisLease(this, request);
        try { return await lease.AcquireAsync(cancellation).ConfigureAwait(false) ? lease : null; }
        catch
        {
            // The server may have granted the permit without telling us. Do not leave it to its expiry.
            lease.ReleaseAsync(CancellationToken.None).Forget();
            throw;
        }
    }

    // Sends one request only, so the time before the call is exact enough.
    public async Task<RecordAnswer> AskAsync(RecordRequest request, CancellationToken cancellation, Action? sending = null) =>
        RecordAnswer.Parse((string?)await RunAsync(Records[request.Operation], request.Key,
            [request.Owner, Milliseconds(request.Time), request.Outputs ?? "", Milliseconds(request.Limit), request.Previous], cancellation).ConfigureAwait(false));

    private static RedisValue Milliseconds(TimeSpan time) => ((long)time.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    private async Task<RedisResult> RunAsync(string script, string key, RedisValue[] arguments, CancellationToken cancellation)
    {
        try
        {
            // A replica can lag behind and answer with an old holder. The client does not apply its own
            // timeout while a connection looks alive but delivers nothing.
            return await _connection!.GetDatabase()
                .ScriptEvaluateAsync(script, [key], arguments, CommandFlags.DemandMaster)
                .WaitAsync(TimeSpan.FromMilliseconds(_options.AsyncTimeout), cancellation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _failed = true;
            throw Failure(ex, cancellation);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _connection, null) is not { } connection) return;
        // After a failure the next scope gets a new connection.
        if (_failed) await connection.DisposeAsync().ConfigureAwait(false);
        else _idle.Keep(_settings, connection);
    }

    /// <summary>Keeps the error code only. Client messages name the endpoint and the user.</summary>
    internal static Exception Failure(Exception ex, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return new OperationCanceledException(cancellation);
        return new CoordinationStoreException(ex switch
        {
            RedisServerException server when Regex.Match(server.Message, "^[A-Z]{3,}") is { Success: true } code =>
                $"Redis rejected the request ({code.Value}).",
            RedisConnectionException connection => $"Cannot connect to Redis ({connection.FailureType}).",
            TimeoutException => "Redis did not answer in time.",
            // The client cancels a request by itself when the connection breaks while it is written.
            OperationCanceledException => "The connection to Redis ended.",
            _ => $"The Redis request failed ({ex.GetType().Name})."
        });
    }

    private sealed class RedisLease(RedisStore store, LeaseRequest request) : ILease
    {
        private readonly RedisValue _holder = Guid.NewGuid().ToString("N");
        private readonly RedisValue _duration = Milliseconds(request.Duration);

        public TimeSpan Validity => request.Duration;
        public TimeSpan Interval => request.Duration / 3;

        internal Task<bool> AcquireAsync(CancellationToken cancellation) =>
            RunAsync(Acquire, [_holder, _duration, request.Permits], cancellation);

        public Task<bool> RenewAsync(CancellationToken cancellation) =>
            RunAsync(Renew, [_holder, _duration], cancellation);

        public Task<bool> ReleaseAsync(CancellationToken cancellation) =>
            RunAsync(Release, [_holder], cancellation);

        private async Task<bool> RunAsync(string script, RedisValue[] arguments, CancellationToken cancellation) =>
            (long)await store.RunAsync(script, request.Key, arguments, cancellation).ConfigureAwait(false) == 1;
    }
}
