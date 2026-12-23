using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>The records of a coordination server in memory. The contract test holds real servers to the same rules.</summary>
internal sealed class Records(Clock clock)
{
    private sealed record Row(string Owner, bool Done, TimeSpan End, string? Outputs);

    private readonly Dictionary<string, Row> _rows = [];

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
        lock (_rows)
        {
            var (operation, key, owner, time, outputs) = request;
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

    /// <summary>Many jobs ask for the same keys at the same moment. Each key goes to one of them.</summary>
    internal static async Task CheckRace(Func<ICoordinationStore> open, int jobs, int rounds)
    {
        var name = $"{Guid.NewGuid()}";
        var won = new int[rounds];
        using var barrier = new Barrier(jobs);
        await Task.WhenAll(Enumerable.Range(0, jobs).Select(job => Task.Factory.StartNew(() =>
        {
            var store = open();
            store.ConnectAsync(default).GetAwaiter().GetResult();
            for (var round = 0; round < rounds; round++)
            {
                // A job that fails never comes back to the barrier.
                if (!barrier.SignalAndWait(TimeSpan.FromMinutes(1))) throw new TimeoutException("Another job stopped.");
                var answer = store.AskAsync(new(RecordOperation.Claim, ResourceKey.Create("step", $"{name} {round}"), $"{job}",
                    TimeSpan.FromMinutes(1)), default).GetAwaiter().GetResult();
                if (answer.State == RecordState.Changed) Interlocked.Increment(ref won[round]);
            }
            store.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }, TaskCreationOptions.LongRunning)));
        Assert.All(won, count => Assert.Equal(1, count));
    }
}
