using Confluent.Kafka;

namespace Super.Messaging.Kafka.Activities;

/// <summary>
/// Messages handed to the workflow from one partition, in delivery order, for as long as the group
/// assigns the partition to this consumer. Kafka stores one position per partition, so it may only
/// move past a message once every earlier one is settled too.
/// </summary>
internal sealed class OffsetLedger
{
    internal sealed class Entry
    {
        internal TopicPartitionOffset Next { get; init; } = null!;
        internal long Received { get; } = Environment.TickCount64;
        internal bool Settled { get; set; }
    }

    private readonly Queue<Entry> _open = new();

    /// <summary>Set when the group takes the partition away. A commit would then harm its new owner.</summary>
    internal bool Revoked { get; set; }

    internal Entry Add(ConsumeResult<byte[], byte[]> message)
    {
        // The committed position is the next message to read.
        var entry = new Entry { Next = new(message.TopicPartition, message.Offset + 1, message.LeaderEpoch) };
        _open.Enqueue(entry);
        return entry;
    }

    /// <summary>
    /// Settles one message and returns the position to commit, or null while an earlier message is open.
    /// Offsets can have gaps from compaction and transactions, so only the delivery order counts.
    /// The message counts as open work until its position is stored.
    /// </summary>
    internal TopicPartitionOffset? Settle(Entry entry)
    {
        entry.Settled = true;
        return _open.TakeWhile(item => item.Settled).LastOrDefault()?.Next;
    }

    /// <summary>The position was stored. Without this call, the next <see cref="Settle"/> returns it again.</summary>
    internal void Committed()
    {
        while (_open.TryPeek(out var first) && first.Settled) _open.Dequeue();
    }

    internal bool HasWaitedFor(TimeSpan limit) =>
        _open.TryPeek(out var first) && Environment.TickCount64 - first.Received > limit.TotalMilliseconds;
}
