using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>One producer and one consumer per topic. They connect when they are first used.</summary>
internal sealed class KafkaSession : BrokerSession
{
    private readonly KafkaOptions _options;
    private readonly Dictionary<string, KafkaConsumer> _consumers = new();
    private IProducer<byte[], byte[]>? _producer;
    private string? _connectionError;
    private bool _closed;

    internal KafkaSession(KafkaOptions options) : base("Kafka", string.IsNullOrWhiteSpace(options.GroupId)
        ? BrokerCapabilities.Publish
        : BrokerCapabilities.Publish | BrokerCapabilities.Receive | BrokerCapabilities.Acknowledge | BrokerCapabilities.DeadLetter) =>
        _options = options;

    public override string? GetAlternative(BrokerCapabilities operation) => operation switch
    {
        BrokerCapabilities.Abandon => "Leave the message unsettled to receive it again in a later connection scope, or use Dead-letter Message.",
        BrokerCapabilities.Peek => "Receive the messages through a connection with another Group ID.",
        _ => "Set Group ID on Kafka Connection."
    };

    public override Task PublishAsync(string destination, BrokerMessage message, CancellationToken token) =>
        SendAsync(destination, KafkaMessages.Write(message), token);

    private async Task SendAsync(string topic, Message<byte[], byte[]> message, CancellationToken token)
    {
        var producer = Producer();
        try { await producer.ProduceAsync(topic, message, token).ConfigureAwait(false); }
        catch (KafkaException ex) { throw KafkaError.Wrap("publish the message", ex.Error, _connectionError); }
        _connectionError = null;
    }

    public override Task<IReadOnlyList<BrokerDelivery>> ReceiveAsync(string source, int maxMessages, TimeSpan maxWait,
        CancellationToken token)
    {
        var consumer = Consumer(source);
        try { return Task.FromResult<IReadOnlyList<BrokerDelivery>>(consumer.Receive(maxMessages, maxWait, token)); }
        catch (BrokerException)
        {
            // Start over with a new consumer. Its error may last, for example after a missing topic.
            lock (_consumers) _consumers.Remove(source);
            consumer.Dispose();
            throw;
        }
    }

    public override Task AcknowledgeAsync(BrokerDelivery delivery, CancellationToken token)
    {
        var item = (KafkaDelivery)delivery;
        return item.Consumer.AcknowledgeAsync(item, token);
    }

    /// <summary>
    /// Kafka has no dead-letter queue. Store a copy with the reason first and then move past the
    /// original. A failure in between leaves a duplicate, never a loss.
    /// </summary>
    public override async Task DeadLetterAsync(BrokerDelivery delivery, string reason, string? description,
        CancellationToken token)
    {
        var item = (KafkaDelivery)delivery;
        if (!item.Copied)
        {
            item.Consumer.CheckOwner(item);
            var topic = string.IsNullOrWhiteSpace(_options.DeadLetterTopic)
                ? item.Original.Topic + ".dead-letter" : _options.DeadLetterTopic;
            await SendAsync(topic, KafkaMessages.DeadLetter(item.Original, reason, description), token).ConfigureAwait(false);
            item.Copied = true;
        }
        await item.Consumer.AcknowledgeAsync(item, token).ConfigureAwait(false);
    }

    private IProducer<byte[], byte[]> Producer()
    {
        lock (_consumers)
        {
            if (_closed) throw new OperationCanceledException();
            return _producer ??= KafkaError.Build(() => new ProducerBuilder<byte[], byte[]>(_options.Producer())
                .SetErrorHandler((_, error) => _connectionError = KafkaError.Connection(_connectionError, error))
                .SetLogHandler((_, _) => { })
                .Build());
        }
    }

    private KafkaConsumer Consumer(string topic)
    {
        lock (_consumers)
        {
            if (_closed) throw new OperationCanceledException();
            if (!_consumers.TryGetValue(topic, out var consumer)) _consumers[topic] = consumer = new(topic, _options);
            return consumer;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        KafkaConsumer[] consumers;
        lock (_consumers)
        {
            _closed = true;
            consumers = _consumers.Values.ToArray();
        }
        _producer?.Dispose();
        // Leaving a group blocks for a moment.
        await Task.WhenAll(consumers.Select(consumer => Task.Run(consumer.Dispose))).ConfigureAwait(false);
    }
}
