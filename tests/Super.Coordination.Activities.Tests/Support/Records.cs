using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>The records of a coordination server in memory. The contract test holds real servers to the same rules.</summary>
internal sealed class Records(Clock clock)
{
    private sealed record Row(string Owner, bool Done, TimeSpan End, string? Outputs);

    private readonly Dictionary<string, Row> _rows = [];
    // The production store for one job follows the same contract.
    private readonly MemoryStore _state = new(clock);

    internal int Claims
    {
        get { lock (_rows) return _rows.Values.Count(row => !row.Done && row.End > clock.Now); }
    }

    internal IReadOnlyCollection<string> Keys
    {
        get { lock (_rows) return [.. _rows.Keys]; }
    }

    internal void Clear()
    {
        lock (_rows) _rows.Clear();
    }

    internal RecordAnswer Ask(RecordRequest request)
    {
        if (request.Operation is RecordOperation.Take or RecordOperation.Read or RecordOperation.Swap)
            return _state.AskAsync(request, default).Result;
        lock (_rows)
        {
            var (operation, key, owner, time, outputs, _, _) = request;
            // Redis deletes an expired record, and a cleanup does so in the databases. No answer may depend on it.
            if (_rows.GetValueOrDefault(key)?.End <= clock.Now) _rows.Remove(key);
            var live = _rows.GetValueOrDefault(key);
            var mine = live?.Owner == owner;
            switch (operation)
            {
                case RecordOperation.Claim or RecordOperation.Mark when live is null:
                    return Write(operation == RecordOperation.Mark);
                case RecordOperation.Claim or RecordOperation.Mark or RecordOperation.Find:
                    return live is null ? default : live.Done ? new(RecordState.Done, live.Outputs) : new(RecordState.Claimed);
                case RecordOperation.Renew when mine && live is { Done: false }:
                    return Write(false);
                case RecordOperation.Complete when mine || live is null:
                    return Write(true);
                case RecordOperation.Clear when live is { Done: false }:
                    return new(RecordState.Claimed);
                case RecordOperation.Release when mine && !live!.Done:
                case RecordOperation.Clear when live is not null:
                    _rows.Remove(key);
                    return new(RecordState.Changed);
                default:
                    return default;
            }

            RecordAnswer Write(bool done)
            {
                _rows[key] = new(owner, done, clock.Now + time, done ? outputs : null);
                return new(RecordState.Changed);
            }
        }
    }
}

/// <summary>What every store must do with a record.</summary>
internal static class RecordContract
{
    /// <param name="open">Opens one more connection to the same server.</param>
    /// <param name="pass">Lets this time pass on the server.</param>
    /// <param name="lease">Time of a claim that must end when twice the time has passed.</param>
    internal static async Task Check(Func<ICoordinationStore> open, Func<TimeSpan, Task> pass, TimeSpan lease)
    {
        await using var one = open();
        await using var two = open();
        await one.ConnectAsync(default);
        await two.ConnectAsync(default);
        var key = ResourceKey.Create("step", $"{Guid.NewGuid()}");
        var hour = TimeSpan.FromHours(1);
        var ten = TimeSpan.FromDays(3650);
        const string outputs = """{"Text":["string","Gr\u00FC\u00DFe \u0000 'quoted' %s @key ""]}""";

        async Task Expect(RecordState state, ICoordinationStore store, RecordOperation operation, string owner = "",
            TimeSpan time = default, string? given = null, string? returned = null) =>
            Assert.Equal(new RecordAnswer(state, returned), await store.AskAsync(new(operation, key, owner, time, given), default));

        // Nothing is there.
        await Expect(RecordState.None, one, RecordOperation.Find);
        await Expect(RecordState.None, one, RecordOperation.Renew, "a", hour);
        await Expect(RecordState.None, one, RecordOperation.Release, "a");
        await Expect(RecordState.None, one, RecordOperation.Clear);

        // A live claim belongs to its owner.
        await Expect(RecordState.Changed, one, RecordOperation.Claim, "a", hour);
        await Expect(RecordState.Claimed, two, RecordOperation.Claim, "b", hour);
        await Expect(RecordState.Claimed, two, RecordOperation.Mark, "b", hour);
        await Expect(RecordState.Claimed, two, RecordOperation.Find);
        await Expect(RecordState.Claimed, two, RecordOperation.Clear);
        await Expect(RecordState.None, two, RecordOperation.Renew, "b", hour);
        await Expect(RecordState.None, two, RecordOperation.Complete, "b", hour, outputs);
        await Expect(RecordState.None, two, RecordOperation.Release, "b");
        await Expect(RecordState.Changed, one, RecordOperation.Renew, "a", hour);

        // A release makes room at once.
        await Expect(RecordState.Changed, one, RecordOperation.Release, "a");
        await Expect(RecordState.None, one, RecordOperation.Release, "a");
        await Expect(RecordState.Changed, two, RecordOperation.Claim, "b", hour);

        // A result replaces the claim, also when the answer to the first request was lost.
        await Expect(RecordState.Changed, two, RecordOperation.Complete, "b", ten, outputs);
        await Expect(RecordState.Changed, two, RecordOperation.Complete, "b", ten, outputs);
        await Expect(RecordState.Done, one, RecordOperation.Claim, "a", hour, returned: outputs);
        await Expect(RecordState.Done, one, RecordOperation.Mark, "a", hour, "{}", returned: outputs);
        await Expect(RecordState.Done, one, RecordOperation.Find, returned: outputs);
        await Expect(RecordState.None, two, RecordOperation.Renew, "b", hour);
        await Expect(RecordState.None, two, RecordOperation.Release, "b");
        await Expect(RecordState.Changed, one, RecordOperation.Clear);
        await Expect(RecordState.None, one, RecordOperation.Find);

        // A mark needs no claim. Its result has no outputs unless the caller gives some.
        await Expect(RecordState.Changed, one, RecordOperation.Mark, "a", hour);
        await Expect(RecordState.Done, two, RecordOperation.Find);
        await Expect(RecordState.Changed, one, RecordOperation.Clear);
        await Expect(RecordState.Changed, one, RecordOperation.Mark, "a", lease, outputs);
        await Expect(RecordState.Done, two, RecordOperation.Find, returned: outputs);

        // An expired result is gone, and so are its outputs.
        await pass(lease * 2);
        await Expect(RecordState.None, one, RecordOperation.Find);
        await Expect(RecordState.None, one, RecordOperation.Clear);
        await Expect(RecordState.Changed, two, RecordOperation.Claim, "b", lease);

        // An expired claim is taken over, and its first owner can no longer change anything.
        await pass(lease * 2);
        await Expect(RecordState.None, two, RecordOperation.Renew, "b", hour);
        await Expect(RecordState.Changed, one, RecordOperation.Claim, "a", hour);
        await Expect(RecordState.None, two, RecordOperation.Complete, "b", hour, outputs);
        await Expect(RecordState.None, two, RecordOperation.Release, "b");
        await Expect(RecordState.Changed, one, RecordOperation.Complete, "a", hour);
        await Expect(RecordState.Done, two, RecordOperation.Find);
        await Expect(RecordState.Changed, one, RecordOperation.Clear);

        // A step that ended after its claim is recorded if no other job has it, also when the claim is deleted by now.
        await Expect(RecordState.Changed, one, RecordOperation.Claim, "a", lease);
        await pass(lease * 2);
        await Expect(RecordState.Changed, one, RecordOperation.Complete, "a", hour, outputs);
        await Expect(RecordState.Done, two, RecordOperation.Claim, "b", hour, returned: outputs);
        await Expect(RecordState.None, two, RecordOperation.Complete, "b", hour);
        await Expect(RecordState.Changed, one, RecordOperation.Clear);
        await Expect(RecordState.Changed, one, RecordOperation.Complete, "a", lease, outputs);
        await Expect(RecordState.Done, two, RecordOperation.Find, returned: outputs);

        // The expired claim or result of another job is no obstacle either.
        await pass(lease * 2);
        await Expect(RecordState.Changed, two, RecordOperation.Complete, "b", hour);
        await Expect(RecordState.Done, one, RecordOperation.Find);
        await Expect(RecordState.Changed, one, RecordOperation.Clear);
    }

    /// <summary>What a store must do with a rate limit and a circuit.</summary>
    /// <param name="slow">How late an answer may be.</param>
    internal static async Task CheckState(Func<ICoordinationStore> open, Func<TimeSpan, Task> pass, TimeSpan slow)
    {
        await using var one = open();
        await using var two = open();
        await one.ConnectAsync(default);
        await two.ConnectAsync(default);
        var key = ResourceKey.Create("limit", $"{Guid.NewGuid()}");
        async Task Take(RecordState state, ICoordinationStore store, int full, int seconds = 20, int limit = 60)
        {
            var answer = await store.AskAsync(new(RecordOperation.Take, key, Time: TimeSpan.FromSeconds(seconds), Limit: TimeSpan.FromSeconds(limit)), default);
            Assert.Equal(state, answer.State);
            Assert.InRange(long.Parse(answer.Outputs!), full * 1000 - slow.TotalMilliseconds, full * 1000);
        }

        // Each permit moves the end further away, for all connections. A refused one changes nothing.
        await Take(RecordState.Changed, one, 20);
        await Take(RecordState.Changed, two, 40);
        await Take(RecordState.Changed, one, 60);
        await Take(RecordState.Claimed, two, 80);
        await Take(RecordState.Claimed, one, 80);
        await Take(RecordState.Changed, two, 62, seconds: 2, limit: 62);
        // The first permit can already be too much, as with a wait that is shorter than the spacing.
        key = ResourceKey.Create("limit", $"{Guid.NewGuid()}");
        await Take(RecordState.Changed, one, 1, seconds: 1);
        await pass(TimeSpan.FromSeconds(1.5));
        await Take(RecordState.Changed, two, 86400, seconds: 86400, limit: 86400);
        await Take(RecordState.Claimed, two, 2 * 86400, seconds: 86400, limit: 86400);

        key = ResourceKey.Create("circuit", $"{Guid.NewGuid()}");
        async Task<long> Read(ICoordinationStore store, string? expected)
        {
            var answer = await store.AskAsync(new(RecordOperation.Read, key), default);
            Assert.Equal(expected is null ? RecordState.None : RecordState.Done, answer.State);
            var parts = answer.Outputs!.Split('|', 2);
            Assert.Equal(expected, parts.ElementAtOrDefault(1));
            return long.Parse(parts[0]);
        }
        async Task Swap(RecordState state, ICoordinationStore store, string owner, string previous, string text, double seconds = 3600) =>
            Assert.Equal(new RecordAnswer(state), await store.AskAsync(new(RecordOperation.Swap, key, owner, TimeSpan.FromSeconds(seconds), text, Previous: previous), default));

        // Only the job that knows the present state can replace it.
        var start = await Read(one, null);
        await Swap(RecordState.Changed, one, "a", "", "1|x|2|3,4");
        await Read(two, "a|1|x|2|3,4");
        await Swap(RecordState.None, two, "b", "", "lost");
        await Swap(RecordState.None, two, "b", "z", "lost");
        await Swap(RecordState.Changed, two, "b", "a", "0||0|");
        await Swap(RecordState.None, one, "c", "a", "lost");
        await Read(one, "b|0||0|");
        await Swap(RecordState.Changed, one, "c", "b", "short", 0.3);
        // An expired state is gone. The time is that of the server.
        await pass(TimeSpan.FromSeconds(1));
        Assert.InRange(await Read(one, null) - start, 995, 1000 + slow.TotalMilliseconds);
        await Swap(RecordState.Changed, two, "d", "", "new");
        await Read(one, "d|new");
    }

    /// <summary>Many jobs ask for the same keys at the same moment. Each key goes to one of them.</summary>
    internal static async Task CheckRace(Func<ICoordinationStore> open, int jobs, int rounds)
    {
        var name = $"{Guid.NewGuid()}";
        var won = new int[rounds];
        await Race(open, jobs, rounds, (store, job, round) =>
        {
            var answer = store.AskAsync(new(RecordOperation.Claim, ResourceKey.Create("step", $"{name} {round}"), $"{job}",
                TimeSpan.FromMinutes(1)), default).GetAwaiter().GetResult();
            if (answer.State == RecordState.Changed) Interlocked.Increment(ref won[round]);
        });
        Assert.All(won, count => Assert.Equal(1, count));
    }

    /// <summary>
    /// Many jobs ask for a permit of the same limits at the same moment. Each limit has five, one per minute.
    /// Every refused job must learn when the next one is free, not when it was before the others came.
    /// </summary>
    internal static async Task CheckLimitRace(Func<ICoordinationStore> open, Func<TimeSpan, Task> pass, int jobs, int rounds)
    {
        var name = $"{Guid.NewGuid()}";
        RecordRequest Take(int round, int seconds) => new(RecordOperation.Take, ResourceKey.Create("limit", $"{name} {round}"),
            Time: TimeSpan.FromSeconds(seconds), Limit: TimeSpan.FromMinutes(5));
        // The jobs find an expired record in one half of the rounds and a permit that is used in the other.
        await using (var store = open())
        {
            await store.ConnectAsync(default);
            for (var round = 0; round < rounds; round++) await store.AskAsync(Take(round, round % 2 == 0 ? 1 : 60), default);
        }
        await pass(TimeSpan.FromSeconds(1.5));
        var answers = Enumerable.Range(0, rounds).Select(_ => new System.Collections.Concurrent.ConcurrentBag<RecordAnswer>()).ToArray();
        await Race(open, jobs, rounds, (store, _, round) => answers[round].Add(store.AskAsync(Take(round, 60), default).GetAwaiter().GetResult()));
        for (var round = 0; round < rounds; round++)
        {
            Assert.Equal(round % 2 == 0 ? 5 : 4, answers[round].Count(answer => answer.State == RecordState.Changed));
            Assert.All(answers[round].Where(answer => answer.State != RecordState.Changed), answer =>
            {
                Assert.Equal(RecordState.Claimed, answer.State);
                Assert.InRange(long.Parse(answer.Outputs!), 300_000, 360_000);
            });
        }
    }

    private static async Task Race(Func<ICoordinationStore> open, int jobs, int rounds, Action<ICoordinationStore, int, int> ask)
    {
        using var barrier = new Barrier(jobs);
        await Task.WhenAll(Enumerable.Range(0, jobs).Select(job => Task.Factory.StartNew(() =>
        {
            var store = open();
            store.ConnectAsync(default).GetAwaiter().GetResult();
            for (var round = 0; round < rounds; round++)
            {
                // A job that fails never comes back to the barrier.
                if (!barrier.SignalAndWait(TimeSpan.FromMinutes(1))) throw new TimeoutException("Another job stopped.");
                ask(store, job, round);
            }
            store.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }, TaskCreationOptions.LongRunning)));
    }
}
