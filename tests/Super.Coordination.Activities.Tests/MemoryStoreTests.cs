using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>How the state of one job is kept. <see cref="RecordContract"/> checks its answers.</summary>
public sealed class MemoryStoreTests
{
    private readonly ManualClock _clock = new();
    private readonly MemoryStore _store;

    public MemoryStoreTests() => _store = new(_clock);

    private RecordAnswer Write(string key, double seconds) =>
        _store.AskAsync(new(RecordOperation.Swap, key, "a", TimeSpan.FromSeconds(seconds), "x", Previous: "a"), default).Result;

    private RecordState Read(string key) => _store.AskAsync(new(RecordOperation.Read, key), default).Result.State;

    [Fact]
    public void OneRequestLooksAtFewOtherRecords()
    {
        Write("lasting", 3600);
        for (var key = 0; key < 1000; key++) Write($"{key}", 1);
        Assert.Equal(1001, _store.Count);
        _clock.Sleep(2);
        // An expired record is gone for its own key at once.
        Assert.Equal(RecordState.None, Read("999"));
        Assert.InRange(_store.Count, 998, 1001);
        // The others are removed by requests for any key.
        for (var request = 0; request < 501; request++) Assert.Equal(RecordState.Done, Read("lasting"));
        Assert.Equal(1, _store.Count);
    }

    [Fact]
    public void ExpiredRecordsDoNotPileUp()
    {
        for (var key = 0; key < 1000; key++)
        {
            Write($"{key}", 5);
            _clock.Sleep(1);
        }
        Assert.InRange(_store.Count, 5, 20);
    }

    [Fact]
    public void RecordThatChangesOftenIsKeptOnce()
    {
        for (var change = 0; change < 10; change++)
        {
            Assert.Equal(RecordState.Changed, Write("often", 5).State);
            _clock.Sleep(1);
        }
        Assert.Equal((RecordState.Done, 1), (Read("often"), _store.Count));
        _clock.Sleep(5);
        Assert.Equal((RecordState.None, 0), (Read("often"), _store.Count));
        Assert.Equal((RecordState.Changed, RecordState.Done), (Write("often", 5).State, Read("often")));
    }
}
