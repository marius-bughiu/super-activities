using System.Diagnostics;
using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>
/// Reads one topic for the consumer group. The client runs its rebalance handlers inside Consume, so
/// every call holds the gate. A background loop polls with paused partitions between receives.
/// Otherwise the group would take the partitions away while the robot works on a message.
/// </summary>
internal sealed class KafkaConsumer : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(100);
    // Waiting messages from several partitions arrive in quick succession. On a busy topic new ones never stop,
    // so filling a batch has its own limit.
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Fill = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<TopicPartition, OffsetLedger> _partitions = new();
    private readonly List<TopicPartitionOffset> _starts = new();
    private readonly string _topic;
    private readonly KafkaOptions _options;
    private readonly IConsumer<byte[], byte[]> _client;
    private Queue<ConsumeResult<byte[], byte[]>> _buffer = new();
    private bool _subscribed;
    private bool _joined;
    private bool _receiving;
    private bool _pause;
    private string? _connectionError;
    private Error? _failure;

    internal KafkaConsumer(string topic, KafkaOptions options)
    {
        (_topic, _options) = (topic, options);
        _client = KafkaError.Build(() => new ConsumerBuilder<byte[], byte[]>(options.Consumer())
            .SetPartitionsAssignedHandler((_, assigned) =>
            {
                (_joined, _pause, _connectionError) = (true, true, null);
                return Begin(assigned);
            })
            // Another assignment follows every change, even if it is empty. The consumer is not ready until then.
            .SetPartitionsRevokedHandler((_, revoked) => Forget(revoked.Select(item => item.TopicPartition)))
            .SetPartitionsLostHandler((_, lost) => Forget(lost.Select(item => item.TopicPartition)))
            .SetErrorHandler((_, error) => _connectionError = KafkaError.Connection(_connectionError, error))
            // Without a handler, the client writes broker names to the standard error stream.
            .SetLogHandler((_, _) => { })
            .Build());
        _ = Task.Run(PollAsync);
    }

    // Nothing may be handed over, and no topic may be called empty, before Kafka has stored where the group starts.
    private bool Ready => _joined && _starts.Count == 0;

    internal KafkaDelivery[] Receive(int maxMessages, TimeSpan maxWait, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        var clock = Stopwatch.StartNew();
        TimeSpan end = default, quiet = default, full = default;
        (bool? ready, var seen) = (null, 0);
        try
        {
            while (true)
                lock (_gate)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    if (!_receiving) _client.Resume(_client.Assignment);
                    _receiving = true;
                    // Joining the group can take longer than a short wait for messages. Count it as connecting.
                    if (ready != Ready) (ready, end) = (Ready, clock.Elapsed + (Ready ? maxWait : _options.Limit));
                    if (seen == 0) full = clock.Elapsed + Fill;
                    if (seen != _buffer.Count) (seen, quiet) = (_buffer.Count, clock.Elapsed + Quiet);
                    var over = _failure != null || clock.Elapsed >= end;
                    var enough = over || seen >= maxMessages || clock.Elapsed >= quiet || clock.Elapsed >= full;
                    if (enough && seen > 0 && _starts.Count == 0) return Take(maxMessages);
                    if (over) return Nothing();
                    Fetch(Slice);
                }
        }
        finally
        {
            lock (_gate)
            {
                _receiving = false;
                if (!_stop.IsCancellationRequested) _client.Pause(_client.Assignment);
            }
        }
    }

    private KafkaDelivery[] Take(int maxMessages)
    {
        var result = new KafkaDelivery[Math.Min(maxMessages, _buffer.Count)];
        for (var i = 0; i < result.Length; i++)
        {
            var next = _buffer.Dequeue();
            result[i] = new(this, _partitions[next.TopicPartition], next);
        }
        return result;
    }

    // An empty result must mean that the topic has no new messages for this consumer.
    private KafkaDelivery[] Nothing()
    {
        if (_failure != null) throw KafkaError.Wrap("receive messages", _failure, _connectionError);
        if (!Ready)
            throw new BrokerException("Kafka did not add this consumer to its group in time. Check the address and the " +
                "sign-in, or raise the timeout. After a killed job, the group first waits for its session to expire.", _connectionError);
        return Array.Empty<KafkaDelivery>();
    }

    /// <summary>Runs the client once. Partitions only come and go in here.</summary>
    private void Fetch(TimeSpan wait)
    {
        try
        {
            if (_subscribed && _partitions.Values.Any(partition => partition.HasWaitedFor(_options.ProcessingTime)))
            {
                // The workflow may be stuck. Give the partitions to another consumer.
                _client.Unsubscribe();
                _subscribed = false;
            }
            if (_receiving && !_subscribed)
            {
                _client.Subscribe(_topic);
                _subscribed = true;
            }
            if (_client.Consume(wait) is { } next && _partitions.ContainsKey(next.TopicPartition)) _buffer.Enqueue(next);
            if (_starts.Count > 0 && _failure == null)
            {
                _client.Commit(_starts);
                _starts.Clear();
            }
        }
        // The process was suspended for longer than the poll limit. The next polls join the group again.
        catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.Local_MaxPollExceeded) { }
        // The next poll goes on with the rebalance. After that, store the positions that are left.
        catch (KafkaException ex) when (IsRebalancing(ex)) { }
        catch (KafkaException ex) { _failure = ex.Error; }
        if (!_pause) return;
        _pause = false;
        if (!_receiving) _client.Pause(_client.Assignment);
    }

    /// <summary>
    /// Decides where to read partitions that the group has just assigned. With its own setting for a start at the
    /// end, the client goes there again until the group stores a first position. It would skip what arrived between
    /// two jobs and what a job received without settling it. Find the end once and store it instead.
    /// </summary>
    private List<TopicPartitionOffset> Begin(List<TopicPartition> assigned)
    {
        try
        {
            if (_options.StartPosition == KafkaStartPosition.Latest && !_stop.IsCancellationRequested)
                foreach (var stored in _client.Committed(assigned, _options.Limit))
                    if (stored.Offset == Offset.Unset)
                        _starts.Add(new(stored.TopicPartition, _client.QueryWatermarkOffsets(stored.TopicPartition, _options.Limit).High));
            foreach (var partition in assigned) _partitions[partition] = new();
        }
        // The client cannot continue after an exception here. Without a ledger, no message is handed over.
        catch (KafkaException ex) { _failure = ex.Error; }
        // Unset means the stored position.
        return assigned.ConvertAll(partition => _starts.Find(start => start.TopicPartition == partition) ?? new(partition, Offset.Unset));
    }

    /// <summary>Commits the partition up to the last message without an open one before it.</summary>
    internal void Acknowledge(KafkaDelivery delivery, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                // Kafka can accept a commit from a former owner, so the check cannot be left to the broker.
                CheckOwner(delivery);
                if (delivery.Partition.Settle(delivery.Entry) is not { } position) return;
                try
                {
                    _client.Commit(new[] { position });
                    delivery.Partition.Committed();
                    return;
                }
                catch (KafkaException ex) when (IsRebalancing(ex))
                {
                    // Polling completes the rebalance. The partition then stays here or is gone.
                    Fetch(Slice);
                }
                catch (KafkaException ex) { throw KafkaError.Wrap("commit the offset", ex.Error, _connectionError); }
            }
        }
    }

    private static bool IsRebalancing(KafkaException ex) =>
        ex.Error.Code is ErrorCode.RebalanceInProgress or ErrorCode.IllegalGeneration or ErrorCode.UnknownMemberId;

    internal void CheckOwner(KafkaDelivery delivery)
    {
        lock (_gate)
            if (delivery.Partition.Revoked)
                throw new BrokerException("This consumer no longer owns the partition of the message, so Kafka delivers " +
                    "it again. For long work, raise Maximum processing time on Kafka Connection.", "PartitionRevoked");
    }

    private void Forget(IEnumerable<TopicPartition> partitions)
    {
        var leaving = partitions.ToArray();
        // The client remembers that a partition is paused. Clear that in case it comes back during a receive.
        _client.Resume(leaving);
        foreach (var partition in leaving)
            if (_partitions.Remove(partition, out var ledger)) ledger.Revoked = true;
        _starts.RemoveAll(start => leaving.Contains(start.TopicPartition));
        _buffer = new(_buffer.Where(item => _partitions.ContainsKey(item.TopicPartition)));
        _joined = false;
    }

    private async Task PollAsync()
    {
        while (true)
        {
            await Task.Delay(PollInterval).ConfigureAwait(false);
            lock (_gate)
            {
                if (_stop.IsCancellationRequested) return;
                Fetch(TimeSpan.Zero);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            try
            {
                _client.Unsubscribe();
                // Leave the group, so that the partitions move on at once. Close does that too, but it has
                // no time limit and can block for good while the group is rebalancing.
                var clock = Stopwatch.StartNew();
                for (var left = false; !left && clock.Elapsed < LeaveLimit;)
                {
                    // The client sends its goodbye while it polls once more without any partitions.
                    left = _client.Assignment.Count == 0;
                    _client.Consume(TimeSpan.FromMilliseconds(50));
                }
            }
            catch (KafkaException)
            {
                // The group notices the missing consumer after its session timeout.
            }
            _client.Dispose();
        }
    }
}
