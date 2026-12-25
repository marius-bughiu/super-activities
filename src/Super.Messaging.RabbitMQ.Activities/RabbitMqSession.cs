using RabbitMQ.Client;
using Super.Messaging.Activities;

namespace Super.Messaging.RabbitMQ.Activities;

/// <summary>
/// One AMQP connection with a channel for publishing and another for consuming, so that a rejected
/// publish does not requeue the received messages.
/// </summary>
internal sealed class RabbitMqSession : BrokerSession
{
    private const BrokerCapabilities Always = BrokerCapabilities.Publish | BrokerCapabilities.Receive |
        BrokerCapabilities.Acknowledge | BrokerCapabilities.Abandon;
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(5);

    private readonly IConnection _connection;
    private readonly string _exchange;
    private readonly string _deadLetterExchange;
    private IChannel? _publisher;
    private IChannel? _consumer;

    internal RabbitMqSession(IConnection connection, string exchange, string? deadLetterExchange)
        : base("RabbitMQ", string.IsNullOrEmpty(deadLetterExchange) ? Always : Always | BrokerCapabilities.DeadLetter)
    {
        _connection = connection;
        _exchange = exchange;
        _deadLetterExchange = deadLetterExchange ?? "";
    }

    public override string? GetAlternative(BrokerCapabilities operation) => operation switch
    {
        BrokerCapabilities.DeadLetter => "Set Dead-letter exchange on RabbitMQ Connection to an existing exchange with a bound queue.",
        BrokerCapabilities.Peek => "Receive the message and use Abandon Message to return it.",
        _ => null
    };

    public override async Task PublishAsync(string destination, BrokerMessage message, CancellationToken token)
    {
        if (message.Key != null)
            throw new BrokerException("RabbitMQ has no message key. Leave Key empty and put the value in Headers.");
        var properties = new BasicProperties
        {
            MessageId = message.MessageId,
            CorrelationId = message.CorrelationId,
            ContentType = message.ContentType,
            Headers = message.Headers.ToDictionary(pair => pair.Key, pair => (object?)pair.Value)
        };
        try { await SendAsync(_exchange, destination, properties, message.Body, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw RabbitMqError.Wrap("publish the message", ex); }
    }

    private async Task SendAsync(string exchange, string routingKey, BasicProperties properties,
        ReadOnlyMemory<byte> body, CancellationToken token)
    {
        properties.Persistent = true;
        if (_publisher is not { IsOpen: true })
            _publisher = await _connection.CreateChannelAsync(new CreateChannelOptions(
                publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), token).ConfigureAwait(false);
        // Mandatory turns a message that no queue would store into an error. The call ends on the confirm.
        await _publisher.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, token).ConfigureAwait(false);
    }

    public override async Task<IReadOnlyList<BrokerDelivery>> ReceiveAsync(string source, int maxMessages,
        TimeSpan maxWait, CancellationToken token)
    {
        try
        {
            if (_consumer is not { IsOpen: true })
                _consumer = await _connection.CreateChannelAsync(cancellationToken: token).ConfigureAwait(false);
            var batch = new RabbitMqBatch(_consumer, source, maxMessages);
            // The prefetch count applies to the next consumer, so the broker sends no more than requested.
            await _consumer.BasicQosAsync(0, (ushort)maxMessages, global: false, token).ConfigureAwait(false);
            var tag = await _consumer.BasicConsumeAsync(source, autoAck: false, consumerTag: "", noLocal: false,
                exclusive: false, arguments: null, batch, token).ConfigureAwait(false);
            await batch.WaitAsync(maxWait, token).ConfigureAwait(false);
            if (!batch.Ended.IsCompleted)
            {
                await _consumer.BasicCancelAsync(tag, noWait: false, token).ConfigureAwait(false);
                // Messages sent before the cancellation arrive before this callback. Keep them all.
                await batch.Ended.WaitAsync(token).ConfigureAwait(false);
            }
            if (!_consumer.IsOpen)
                throw new BrokerException("RabbitMQ closed the channel while receiving.", RabbitMqError.Code(_consumer.CloseReason));
            if (batch.Failure != null) throw batch.Failure;
            if (batch is { CanceledByBroker: true, Deliveries.Count: 0 })
                throw new BrokerException("RabbitMQ canceled the consumer. The queue may have been deleted.");
            return batch.Deliveries;
        }
        catch (Exception ex)
        {
            // Messages can already be on their way. Closing the channel returns them to the queue.
            var channel = _consumer;
            _consumer = null;
            if (channel != null) await channel.DisposeAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException) throw;
            throw RabbitMqError.Wrap("receive messages", ex);
        }
    }

    public override Task AcknowledgeAsync(BrokerDelivery delivery, CancellationToken token) =>
        SettleAsync((RabbitMqDelivery)delivery, item => item.Channel.BasicAckAsync(item.Tag, multiple: false, token));

    // Since RabbitMQ 4.3 only a reject counts towards a quorum queue's delivery limit. A nack would let
    // a message that always fails come back forever.
    public override Task AbandonAsync(BrokerDelivery delivery, CancellationToken token) =>
        SettleAsync((RabbitMqDelivery)delivery, item => item.Channel.BasicRejectAsync(item.Tag, requeue: true, token));

    /// <summary>
    /// A reject has no field for a reason. Publish a copy that carries it, wait for the confirm and only
    /// then acknowledge the original. A failure in between leaves a duplicate, never a loss.
    /// </summary>
    public override Task DeadLetterAsync(BrokerDelivery delivery, string reason, string? description,
        CancellationToken token) => SettleAsync((RabbitMqDelivery)delivery, async item =>
    {
        // Do not send the copy if the original can no longer be settled.
        if (!item.Channel.IsOpen) throw Closed(item);
        var properties = new BasicProperties(item.Properties);
        var headers = item.Properties.Headers is { } original ? new Dictionary<string, object?>(original) : new();
        // They count the deliveries of the original queue.
        headers.Remove(RabbitMqBatch.DeliveryCountHeader);
        headers.Remove("x-acquired-count");
        headers[DeadLetterHeaders.Reason] = reason;
        headers.Remove(DeadLetterHeaders.Description);
        if (description != null) headers[DeadLetterHeaders.Description] = description;
        headers[DeadLetterHeaders.Source] = item.Message.Source;
        properties.Headers = headers;
        // The copy must not expire, and a user ID other than the current user would close the channel.
        properties.ClearExpiration();
        properties.ClearUserId();
        await SendAsync(_deadLetterExchange, item.Message.Key ?? "", properties, item.Message.Body, token).ConfigureAwait(false);
        await item.Channel.BasicAckAsync(item.Tag, multiple: false, token).ConfigureAwait(false);
    });

    private static async Task SettleAsync(RabbitMqDelivery delivery, Func<RabbitMqDelivery, ValueTask> settle)
    {
        try
        {
            if (!delivery.Channel.IsOpen) throw Closed(delivery);
            await settle(delivery).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw RabbitMqError.Wrap("settle the message", ex); }
    }

    private static BrokerException Closed(RabbitMqDelivery delivery) => new(
        "RabbitMQ closed the channel that delivered this message and will deliver it again.",
        RabbitMqError.Code(delivery.Channel.CloseReason));

    public override async ValueTask DisposeAsync()
    {
        // The broker handles earlier acknowledgements before it answers the close. It requeues the rest.
        await _connection.CloseAsync(Constants.ReplySuccess, "Workflow scope closed", CloseLimit, abort: true)
            .ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
