using System.Diagnostics;
using System.Globalization;
using System.Text;
using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;

namespace Super.Messaging.ServiceBus.Activities;

/// <summary>A locked message. Its lock is renewed until the message is settled or the time limit ends.</summary>
internal sealed class ServiceBusDelivery : BrokerDelivery
{
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ClockPause = TimeSpan.FromSeconds(1);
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

    // The receiver never extends a lock by itself.
    private async Task RenewAsync(TimeSpan processingTime)
    {
        var watch = Stopwatch.StartNew();
        for (var first = true; !_stop.IsCancellationRequested; first = false)
        {
            var delay = NextDelay(Original.LockedUntil - DateTimeOffset.UtcNow, first);
            if (watch.Elapsed + delay >= processingTime) return;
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

    /// <summary>
    /// Renews at half of the remaining time, so that a failed renewal can be repeated. The first one also comes in
    /// time for a lock that is nearly over. Later ones keep a pause, and a longer one if the lock seems to have ended
    /// right after a renewal. The clock of the robot is then ahead.
    /// </summary>
    internal static TimeSpan NextDelay(TimeSpan left, bool first)
    {
        var delay = left > TimeSpan.Zero ? left / 2 : TimeSpan.Zero;
        var pause = first ? TimeSpan.Zero : left > TimeSpan.Zero ? RetryPause : ClockPause;
        return delay > pause ? delay : pause;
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
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };
}
