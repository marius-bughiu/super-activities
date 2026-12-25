using System.Activities;
using System.Text;

namespace Super.Messaging.Activities.Tests;

/// <summary>An in-memory queue that records every provider call and redelivers unsettled messages.</summary>
internal sealed class FakeBroker
{
    internal const BrokerCapabilities Everything = (BrokerCapabilities)63;
    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly LinkedList<BrokerMessage> _ready = new();

    internal BrokerCapabilities Capabilities { get; init; } = Everything;

    /// <summary>Runs before each call. It can block, throw or observe the provider's token.</summary>
    internal Func<string, CancellationToken, Task> Before { get; init; } = (_, _) => Task.CompletedTask;

    internal List<(BrokerMessage Message, string Reason, string? Description)> DeadLetters { get; } = [];
    internal List<(string Destination, BrokerMessage Message)> Published { get; } = [];
    internal string[] Calls { get { lock (_gate) return [.. _calls]; } }
    internal string[] Waiting { get { lock (_gate) return [.. _ready.Select(message => message.Text)]; } }

    internal static FakeBroker With(params string[] bodies)
    {
        var broker = new FakeBroker();
        foreach (var body in bodies) broker.Add(body);
        return broker;
    }

    internal void Add(string body, int deliveries = 0)
    {
        lock (_gate) _ready.AddLast(new BrokerMessage(Encoding.UTF8.GetBytes(body))
        {
            MessageId = "id-" + body, Source = "orders", DeliveryCount = deliveries
        });
    }

    internal void Record(string call) { lock (_gate) _calls.Add(call); }

    private sealed class Delivery(BrokerMessage message) : BrokerDelivery(message);

    internal sealed class Session(FakeBroker broker) : BrokerSession("Fake broker", broker.Capabilities)
    {
        private readonly HashSet<BrokerDelivery> _open = [];

        public override string? GetAlternative(BrokerCapabilities operation) =>
            operation == BrokerCapabilities.Peek ? "Receive the message instead." : null;

        private Task Call(string name, CancellationToken token)
        {
            broker.Record(name);
            return broker.Before(name, token);
        }

        public override async Task PublishAsync(string destination, BrokerMessage message, CancellationToken token)
        {
            await Call("publish", token);
            broker.Published.Add((destination, message));
        }

        public override async Task<IReadOnlyList<BrokerDelivery>> ReceiveAsync(string source, int maxMessages,
            TimeSpan maxWait, CancellationToken token)
        {
            await Call("receive", token);
            var result = new List<BrokerDelivery>();
            lock (broker._gate)
            {
                while (result.Count < maxMessages && broker._ready.First is { } next)
                {
                    broker._ready.RemoveFirst();
                    var count = next.Value.DeliveryCount + 1;
                    var delivery = new Delivery(new BrokerMessage(next.Value.Body.ToArray())
                    {
                        MessageId = next.Value.MessageId, Source = source, DeliveryCount = count, Redelivered = count > 1
                    });
                    _open.Add(delivery);
                    result.Add(delivery);
                }
            }
            if (result.Count == 0) await Task.Delay(maxWait, token);
            return result;
        }

        private async Task Settle(string name, BrokerDelivery delivery, CancellationToken token)
        {
            await Call(name, token);
            lock (broker._gate) if (!_open.Remove(delivery)) throw new InvalidOperationException("Unknown delivery.");
        }

        public override Task AcknowledgeAsync(BrokerDelivery delivery, CancellationToken token) =>
            Settle("acknowledge", delivery, token);

        public override async Task AbandonAsync(BrokerDelivery delivery, CancellationToken token)
        {
            await Settle("abandon", delivery, token);
            lock (broker._gate) broker._ready.AddFirst(delivery.Message);
        }

        public override async Task DeadLetterAsync(BrokerDelivery delivery, string reason, string? description,
            CancellationToken token)
        {
            await Settle("dead-letter", delivery, token);
            broker.DeadLetters.Add((delivery.Message, reason, description));
        }

        public override async Task<IReadOnlyList<BrokerMessage>> PeekAsync(string source, int maxMessages,
            CancellationToken token)
        {
            await Call("peek", token);
            lock (broker._gate) return broker._ready.Take(maxMessages).ToArray();
        }

        public override async ValueTask DisposeAsync()
        {
            await Call("close", CancellationToken.None);
            lock (broker._gate)
            {
                foreach (var delivery in _open.Reverse()) broker._ready.AddFirst(delivery.Message);
                _open.Clear();
            }
        }
    }
}

/// <summary>A provider scope over <see cref="FakeBroker"/> with a password like the real ones.</summary>
public sealed class FakeConnection : BrokerConnection
{
    private readonly FakeBroker _broker;

    internal FakeConnection(FakeBroker broker, params Activity[] steps) : base("Fake Connection")
    {
        _broker = broker;
        var body = new System.Activities.Statements.Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        Body = new ActivityAction { Handler = body };
    }

    /// <summary>A plain text credential, to show that not even this reaches telemetry.</summary>
    public InArgument<string> Password { get; set; } = "synthetic-password";

    protected override Func<CancellationToken, Task<BrokerSession>> PrepareSession(NativeActivityContext context,
        TimeSpan timeout)
    {
        _ = Password.Get(context);
        return async token =>
        {
            _broker.Record("open");
            await _broker.Before("open", token);
            return new FakeBroker.Session(_broker);
        };
    }
}
