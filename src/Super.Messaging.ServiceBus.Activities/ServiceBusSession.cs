using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;

namespace Super.Messaging.ServiceBus.Activities;

/// <summary>Peek-lock receivers and senders of one client, created on first use and kept for the scope.</summary>
internal sealed class ServiceBusSession : BrokerSession
{
    private const int MaxReasonLength = 4096;
    private const string DeadLetterQueue = "/$DeadLetterQueue";
    private static readonly TimeSpan ReturnLimit = TimeSpan.FromSeconds(2);

    private readonly ServiceBusClient _client;
    private readonly TimeSpan _processingTime;
    private readonly ConcurrentDictionary<string, ServiceBusSender> _senders = new();
    private readonly ConcurrentDictionary<string, ServiceBusReceiver> _receivers = new();
    private readonly ConcurrentDictionary<ServiceBusDelivery, bool> _locked = new();

    internal ServiceBusSession(ServiceBusClient client, TimeSpan processingTime) : base("Service Bus",
        BrokerCapabilities.Publish | BrokerCapabilities.Receive | BrokerCapabilities.Acknowledge |
        BrokerCapabilities.Abandon | BrokerCapabilities.DeadLetter | BrokerCapabilities.Peek) =>
        (_client, _processingTime) = (client, processingTime);

    public override Task PublishAsync(string destination, BrokerMessage message, CancellationToken token) =>
        RunAsync("publish the message", async () =>
        {
            var outgoing = new ServiceBusMessage(message.Body)
            {
                MessageId = message.MessageId, CorrelationId = message.CorrelationId, ContentType = message.ContentType
            };
            // A session ID keeps related messages in order. It is also the key for a partitioned entity.
            if (message.Key != null) outgoing.SessionId = message.Key;
            foreach (var (name, value) in message.Headers) outgoing.ApplicationProperties[name] = value;
            await _senders.GetOrAdd(destination, _client.CreateSender).SendMessageAsync(outgoing, token).ConfigureAwait(false);
        });

    public override async Task<IReadOnlyList<BrokerDelivery>> ReceiveAsync(string source, int maxMessages,
        TimeSpan maxWait, CancellationToken token)
    {
        IReadOnlyList<BrokerDelivery> result = Array.Empty<BrokerDelivery>();
        await RunAsync("receive messages", async () =>
        {
            var receiver = Receiver(source);
            var messages = await receiver.ReceiveMessagesAsync(maxMessages, maxWait, token).ConfigureAwait(false);
            result = messages.Select(message => ServiceBusDelivery.Start(receiver, message, source, _processingTime)).ToArray();
            foreach (ServiceBusDelivery delivery in result) _locked[delivery] = true;
        }).ConfigureAwait(false);
        return result;
    }

    // Peeking does not lock. A second call continues after the last message of the first.
    public override async Task<IReadOnlyList<BrokerMessage>> PeekAsync(string source, int maxMessages, CancellationToken token)
    {
        IReadOnlyList<BrokerMessage> result = Array.Empty<BrokerMessage>();
        await RunAsync("peek messages", async () => result =
            (await Receiver(source).PeekMessagesAsync(maxMessages, null, token).ConfigureAwait(false))
            .Select(message => ServiceBusDelivery.Read(message, source, peeked: true)).ToArray()).ConfigureAwait(false);
        return result;
    }

    public override Task AcknowledgeAsync(BrokerDelivery delivery, CancellationToken token) =>
        SettleAsync(delivery, item => item.Receiver.CompleteMessageAsync(item.Original, token));

    public override Task AbandonAsync(BrokerDelivery delivery, CancellationToken token) =>
        SettleAsync(delivery, item => item.Receiver.AbandonMessageAsync(item.Original, null, token));

    public override Task DeadLetterAsync(BrokerDelivery delivery, string reason, string? description,
        CancellationToken token)
    {
        if (reason.Length > MaxReasonLength || description?.Length > MaxReasonLength)
            throw new BrokerException($"Service Bus accepts at most {MaxReasonLength} characters in Reason and in Description.");
        return SettleAsync(delivery, item => item.Receiver.DeadLetterMessageAsync(item.Original, reason, description, token));
    }

    private Task SettleAsync(BrokerDelivery delivery, Func<ServiceBusDelivery, Task> settle) =>
        RunAsync("settle the message", async () =>
        {
            var item = (ServiceBusDelivery)delivery;
            await settle(item).ConfigureAwait(false);
            // Keep renewing after a failure, so that a retry still finds the message locked.
            _locked.TryRemove(item, out _);
            item.StopRenewal();
        });

    // The client accepts "topic/Subscriptions/name" as a queue name. The dead-letter part is an option,
    // because the name must match a connection string that is limited to one entity.
    private ServiceBusReceiver Receiver(string source) => _receivers.GetOrAdd(source, name =>
    {
        var deadLetter = name.EndsWith(DeadLetterQueue, StringComparison.OrdinalIgnoreCase);
        return _client.CreateReceiver(deadLetter ? name[..^DeadLetterQueue.Length] : name, new ServiceBusReceiverOptions
        {
            SubQueue = deadLetter ? SubQueue.DeadLetter : SubQueue.None,
            // The lock of a prefetched message runs out while the robot works on an earlier one.
            PrefetchCount = 0
        });
    });

    private static async Task RunAsync(string action, Func<Task> work)
    {
        try { await work().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw ServiceBusError.Wrap(action, ex); }
    }

    public override async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(ReturnLimit);
        foreach (var item in _locked.Keys) item.StopRenewal();
        try
        {
            // Unlock the rest, so that another robot does not wait for the locks to expire.
            await Task.WhenAll(_locked.Keys.Select(item => item.Receiver.AbandonMessageAsync(item.Original, null, limit.Token)))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // An expired lock or a lost connection returns the message as well.
        }
        try { await Task.WhenAll(_receivers.Values.Select(item => item.CloseAsync(limit.Token))).ConfigureAwait(false); }
        finally { await _client.DisposeAsync().ConfigureAwait(false); }
    }
}
