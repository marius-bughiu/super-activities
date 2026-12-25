using System.Diagnostics;
using System.Globalization;
using System.Text;
using RabbitMQ.Client;
using Super.Messaging.Activities;

namespace Super.Messaging.RabbitMQ.Activities;

internal sealed class RabbitMqDelivery : BrokerDelivery
{
    internal RabbitMqDelivery(IChannel channel, ulong tag, BasicProperties properties, BrokerMessage message) : base(message) =>
        (Channel, Tag, Properties) = (channel, tag, properties);

    // A delivery tag is only valid on the channel that issued it.
    internal IChannel Channel { get; }
    internal ulong Tag { get; }
    internal BasicProperties Properties { get; }
}

/// <summary>Collects the messages for one Receive Messages call.</summary>
internal sealed class RabbitMqBatch(IChannel channel, string source, int maxMessages) : AsyncDefaultBasicConsumer(channel)
{
    // Waiting messages arrive in quick succession. After this pause the queue is empty. On a busy queue new
    // ones never stop, so filling a batch has its own limit.
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Fill = TimeSpan.FromSeconds(1);

    /// <summary>Failed deliveries of a message from a quorum queue.</summary>
    internal const string DeliveryCountHeader = "x-delivery-count";

    // Internal header of the client's publisher confirms.
    private const string SequenceHeader = "x-dotnet-pub-seq-no";

    private readonly SemaphoreSlim _arrived = new(0);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Complete once no more messages can arrive. Read <see cref="Deliveries"/> after that.</summary>
    internal Task Ended => _ended.Task;

    internal List<BrokerDelivery> Deliveries { get; } = new();

    internal bool CanceledByBroker { get; private set; }

    /// <summary>Why a message could not be read.</summary>
    internal Exception? Failure { get; private set; }

    internal async Task WaitAsync(TimeSpan maxWait, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        if (!await _arrived.WaitAsync(maxWait, token).ConfigureAwait(false)) return;
        var full = clock.Elapsed + Fill;
        for (var i = 1; i < maxMessages && clock.Elapsed < full && clock.Elapsed < maxWait; i++)
            if (!await _arrived.WaitAsync(Pause, token).ConfigureAwait(false)) return;
    }

    public override Task HandleBasicDeliverAsync(string consumerTag, ulong deliveryTag, bool redelivered, string exchange,
        string routingKey, IReadOnlyBasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
    {
        try
        {
            var headers = new Dictionary<string, string>();
            foreach (var (name, value) in properties.Headers ?? new Dictionary<string, object?>())
                if (name != SequenceHeader && Text(value) is { } text) headers[name] = text;
            // The client reuses the body buffer after this method.
            Deliveries.Add(new RabbitMqDelivery(Channel, deliveryTag, new BasicProperties(properties), new BrokerMessage(body.ToArray())
            {
                Source = source,
                MessageId = properties.MessageId,
                CorrelationId = properties.CorrelationId,
                Key = routingKey,
                ContentType = properties.ContentType,
                Headers = headers,
                Redelivered = redelivered,
                // Quorum queues count failed deliveries. Classic queues only set the redelivered flag and pass on
                // any value that the publisher has put into this header.
                DeliveryCount = properties.Headers?.TryGetValue(DeliveryCountHeader, out var failed) == true &&
                    failed is long count and >= 0 and < int.MaxValue ? (int)count + 1 : null
            }));
        }
        // The client swallows an error from this method, and the queue would look empty.
        catch (Exception ex) { Failure = ex; }
        _arrived.Release();
        return Task.CompletedTask;
    }

    public override Task HandleBasicCancelAsync(string consumerTag, CancellationToken cancellationToken = default)
    {
        CanceledByBroker = true;
        return base.HandleBasicCancelAsync(consumerTag, cancellationToken);
    }

    // Called after a cancellation by either side and when the channel closes.
    protected override Task OnCancelAsync(string[] consumerTags, CancellationToken cancellationToken = default)
    {
        _ended.TrySetResult();
        _arrived.Release(maxMessages);
        return base.OnCancelAsync(consumerTags, cancellationToken);
    }

    // AMQP strings arrive as bytes. Tables and lists, such as x-death, have no text form.
    private static string? Text(object? value) => value switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        string text => text,
        bool flag => flag ? "true" : "false",
        AmqpTimestamp time => time.UnixTime.ToString(CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => null
    };
}
