using System.Activities;
using System.Net;
using System.Security;
using Azure.Core.Amqp;
using Azure.Messaging.ServiceBus;

namespace Super.Messaging.ServiceBus.Activities.Tests;

/// <summary>Records every call to the Azure client. Messages come from the SDK's own model factory.</summary>
internal sealed class FakeServiceBus : ServiceBusClient
{
    internal const string ConnectionString =
        "Endpoint=sb://synthetic.example/;SharedAccessKeyName=synthetic-name;SharedAccessKey=synthetic-key";
    private readonly List<string> _calls = [];

    internal string[] Calls { get { lock (_calls) return [.. _calls]; } }
    internal List<ServiceBusMessage> Sent { get; } = [];
    internal Queue<ServiceBusReceivedMessage> Ready { get; } = new();
    internal ServiceBusClientOptions? Options { get; private set; }

    /// <summary>Runs in place of one named call and can throw or wait.</summary>
    internal Func<string, CancellationToken, Task> On { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>Refuses to renew a lock that has ended, as the service does.</summary>
    internal bool EndsLocks { get; init; }

    internal int Count(string call) => Calls.Count(item => item == call);

    internal static ServiceBusReceivedMessage Message(string body, string id = "id-1", int deliveries = 1,
        TimeSpan? locked = null, IDictionary<string, object>? properties = null) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(BinaryData.FromString(body), messageId: id,
            correlationId: "request-1", contentType: "text/plain", properties: properties, lockTokenGuid: Guid.NewGuid(),
            deliveryCount: deliveries, lockedUntil: DateTimeOffset.UtcNow + (locked ?? TimeSpan.FromMinutes(5)));

    private Task Call(string call, CancellationToken token)
    {
        lock (_calls) _calls.Add(call);
        return On(call.Split(' ')[0], token);
    }

    public override ServiceBusSender CreateSender(string name)
    {
        lock (_calls) _calls.Add("sender " + name);
        return new Sender(this);
    }

    public override ServiceBusReceiver CreateReceiver(string name, ServiceBusReceiverOptions options)
    {
        lock (_calls) _calls.Add($"receiver {name} {options.SubQueue} {options.ReceiveMode} prefetch={options.PrefetchCount}");
        return new Receiver(this);
    }

    public override ValueTask DisposeAsync() => new(Call("client.dispose", CancellationToken.None));

    private sealed class Sender(FakeServiceBus bus) : ServiceBusSender
    {
        public override async Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            await bus.Call("send", cancellationToken);
            bus.Sent.Add(message);
        }
    }

    private sealed class Receiver(FakeServiceBus bus) : ServiceBusReceiver
    {
        public override async Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(int maxMessages,
            TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
        {
            await bus.Call($"receive {maxMessages} {maxWaitTime}", cancellationToken);
            var result = new List<ServiceBusReceivedMessage>();
            while (result.Count < maxMessages && bus.Ready.TryDequeue(out var next)) result.Add(next);
            return result;
        }

        public override async Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages,
            long? fromSequenceNumber = null, CancellationToken cancellationToken = default)
        {
            await bus.Call($"peek {maxMessages} from={fromSequenceNumber}", cancellationToken);
            return [.. bus.Ready.Take(maxMessages)];
        }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default) =>
            bus.Call("complete " + message.MessageId, cancellationToken);

        public override Task AbandonMessageAsync(ServiceBusReceivedMessage message,
            IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default) =>
            bus.Call("abandon " + message.MessageId, cancellationToken);

        public override Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
            string? deadLetterErrorDescription = null, CancellationToken cancellationToken = default) =>
            bus.Call($"deadletter {message.MessageId} {deadLetterReason} {deadLetterErrorDescription ?? "none"}", cancellationToken);

        public override async Task RenewMessageLockAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            await bus.Call("renew " + message.MessageId, cancellationToken);
            if (bus.EndsLocks && message.LockedUntil <= DateTimeOffset.UtcNow)
                throw new ServiceBusException("synthetic", ServiceBusFailureReason.MessageLockLost);
            // The SDK updates the message after a renewal. Its setter is internal.
            message.GetRawAmqpMessage().MessageAnnotations["x-opt-locked-until"] = DateTime.UtcNow.AddSeconds(1);
        }

        public override Task CloseAsync(CancellationToken cancellationToken = default) => bus.Call("receiver.close", cancellationToken);
    }

    internal static InArgument<SecureString> Secret(string value)
    {
        var secret = new NetworkCredential("", value).SecurePassword;
        return new InArgument<SecureString>(_ => secret);
    }

    internal ServiceBusConnection Scope(params Activity[] steps)
    {
        var body = new System.Activities.Statements.Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        return new()
        {
            ConnectionString = Secret(ConnectionString),
            Body = new ActivityAction { Handler = body },
            CreateClient = (value, options) =>
            {
                if (value != ConnectionString) throw new InvalidOperationException("Unexpected connection string.");
                Options = options;
                return this;
            }
        };
    }

    /// <summary>A message whose body is one AMQP value, as JMS clients send it.</summary>
    internal static ServiceBusReceivedMessage ValueMessage(object value)
    {
        var raw = new AmqpAnnotatedMessage(AmqpMessageBody.FromValue(value));
        raw.Header.DeliveryCount = 1;
        return ServiceBusReceivedMessage.FromAmqpMessage(raw, BinaryData.FromBytes(Guid.NewGuid().ToByteArray()));
    }
}
