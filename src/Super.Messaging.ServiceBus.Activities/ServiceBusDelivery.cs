using System.Diagnostics;
using System.Globalization;
using System.Text;
using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;

namespace Super.Messaging.ServiceBus.Activities;

/// <summary>A locked message. Its lock is renewed until the message is settled or the time limit ends.</summary>
internal sealed class ServiceBusDelivery : BrokerDelivery
{
    private static readonly TimeSpan MinDelay = TimeSpan.FromSeconds(1);
    private readonly CancellationTokenSource _stop = new();

    private ServiceBusDelivery(ServiceBusReceiver receiver, ServiceBusReceivedMessage original, BrokerMessage message)
        : base(message) => (Receiver, Original) = (receiver, original);

    internal ServiceBusReceiver Receiver { get; }
    internal ServiceBusReceivedMessage Original { get; }

    internal static ServiceBusDelivery Start(ServiceBusReceiver receiver, ServiceBusReceivedMessage original,
        string source, TimeSpan processingTime)
    {
        var delivery = new ServiceBusDelivery(receiver, original, Read(original, source, peeked: false));
        _ = delivery.RenewAsync(processingTime);
        return delivery;
    }

    internal void StopRenewal() => _stop.Cancel();

    // The receiver never extends a lock by itself. Renew at half of the remaining time.
    private async Task RenewAsync(TimeSpan processingTime)
    {
        var watch = Stopwatch.StartNew();
        while (!_stop.IsCancellationRequested)
        {
            var delay = (Original.LockedUntil - DateTimeOffset.UtcNow) / 2;
            if (delay < MinDelay) delay = MinDelay;
            if (watch.Elapsed + delay > processingTime) return;
            try
            {
                await Task.Delay(delay, _stop.Token).ConfigureAwait(false);
                await Receiver.RenewMessageLockAsync(Original, _stop.Token).ConfigureAwait(false);
            }
            // Try again while there is time. If the lock is lost, settling the message reports it.
            catch (Exception) when (_stop.IsCancellationRequested || Original.LockedUntil > DateTimeOffset.UtcNow) { }
            catch (Exception) { return; }
        }
    }

    internal static BrokerMessage Read(ServiceBusReceivedMessage message, string source, bool peeked) => new(Body(message))
    {
        Source = source,
        MessageId = message.MessageId,
        CorrelationId = message.CorrelationId,
        Key = message.SessionId ?? message.PartitionKey,
        ContentType = message.ContentType,
        Headers = message.ApplicationProperties.ToDictionary(pair => pair.Key, pair => Text(pair.Value)),
        DeliveryCount = message.DeliveryCount,
        // A receive counts itself. A peek does not.
        Redelivered = message.DeliveryCount > (peeked ? 0 : 1)
    };

    // JMS clients send text as a single AMQP value instead of data.
    private static byte[] Body(ServiceBusReceivedMessage message) =>
        !message.GetRawAmqpMessage().Body.TryGetValue(out var value) ? message.Body.ToArray()
        : value as byte[] ?? Encoding.UTF8.GetBytes(Text(value));

    private static string Text(object? value) => value switch
    {
        DateTime or DateTimeOffset => ((IFormattable)value).ToString("O", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };
}
