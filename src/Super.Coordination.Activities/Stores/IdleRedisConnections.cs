using StackExchange.Redis;

namespace Super.Coordination.Activities;

/// <summary>
/// Redis connections that wait for the next scope with the same connection string, because opening one takes
/// several round trips. A scope has its connection for itself, so a broken one stops no other scope.
/// </summary>
internal sealed class IdleRedisConnections(TimeSpan limit, int capacity)
{
    // Firewalls forget an unused connection after some minutes and tell nobody.
    internal static readonly IdleRedisConnections Shared = new(TimeSpan.FromSeconds(30), capacity: 4);

    private sealed record Entry(string Settings, ConnectionMultiplexer Connection, Timer Expiry);
    private readonly List<Entry> _entries = [];

    /// <summary>The connection that was used last, or null. The caller owns it now.</summary>
    internal ConnectionMultiplexer? Take(string settings) => Remove(entry => entry.Settings == settings);

    /// <summary>Closes the connection after the limit unless somebody takes it. The oldest one makes room for it.</summary>
    internal void Keep(string settings, ConnectionMultiplexer connection)
    {
        ConnectionMultiplexer? oldest;
        lock (_entries)
        {
            oldest = _entries.Count < capacity ? null : Take(_entries[0]);
            _entries.Add(new(settings, connection, new Timer(_ => Close(Remove(entry => entry.Connection == connection)),
                null, limit, Timeout.InfiniteTimeSpan)));
        }
        Close(oldest);
    }

    private static void Close(ConnectionMultiplexer? connection) => connection?.DisposeAsync().AsTask().Forget();

    private ConnectionMultiplexer? Remove(Predicate<Entry> match)
    {
        lock (_entries)
        {
            return _entries.FindLast(match) is { } entry ? Take(entry) : null;
        }
    }

    private ConnectionMultiplexer Take(Entry entry)
    {
        _entries.Remove(entry);
        entry.Expiry.Dispose();
        return entry.Connection;
    }
}
