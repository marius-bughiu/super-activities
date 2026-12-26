using Confluent.Kafka;
using Xunit;

namespace Super.Messaging.Kafka.Activities.Tests;

public sealed class OffsetLedgerTests
{
    private readonly OffsetLedger _ledger = new();

    private OffsetLedger.Entry Add(long offset) => _ledger.Add(new()
    {
        TopicPartitionOffset = new("orders", 3, offset, leaderEpoch: 7)
    });

    [Fact]
    public void OnlyMessagesWithoutAnOpenOneBeforeThemAreCommitted()
    {
        // Offsets 7 and 8 belong to a transaction marker and a compacted message, which are never delivered.
        var (five, six, nine, ten) = (Add(5), Add(6), Add(9), Add(10));
        Assert.Null(_ledger.Settle(nine));
        Assert.Null(_ledger.Settle(six));
        var position = _ledger.Settle(five);
        // The committed position is the next message to read.
        Assert.Equal(new("orders", 3, 10), position);
        Assert.Equal(7, position!.LeaderEpoch);
        _ledger.Committed();
        Assert.Equal(11, _ledger.Settle(ten)!.Offset.Value);
    }

    [Fact]
    public void APositionStaysPendingUntilTheCommitSucceeds()
    {
        var (first, second, third) = (Add(0), Add(1), Add(2));
        Assert.Equal(1, _ledger.Settle(first)!.Offset.Value);
        // The commit failed. Both a retry and the next message commit the position.
        Assert.Equal(1, _ledger.Settle(first)!.Offset.Value);
        Assert.Equal(1, _ledger.Settle(third)!.Offset.Value);
        Assert.Equal(3, _ledger.Settle(second)!.Offset.Value);
        _ledger.Committed();
        Assert.Null(_ledger.Settle(third));
    }

    [Fact]
    public async Task OnlyTheOldestOpenMessageCountsAsWaiting()
    {
        Assert.False(_ledger.HasWaitedFor(TimeSpan.Zero));
        var first = Add(0);
        await Task.Delay(300);
        var second = Add(1);
        Assert.True(_ledger.HasWaitedFor(TimeSpan.FromMilliseconds(200)));
        _ledger.Settle(first);
        // The commit has not succeeded, so the message can still need a retry.
        Assert.True(_ledger.HasWaitedFor(TimeSpan.FromMilliseconds(200)));
        _ledger.Committed();
        Assert.False(_ledger.HasWaitedFor(TimeSpan.FromMilliseconds(200)));
        _ledger.Settle(second);
        _ledger.Committed();
        Assert.False(_ledger.HasWaitedFor(TimeSpan.Zero));
    }
}
