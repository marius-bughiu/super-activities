using System.Reflection;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Super.Messaging.RabbitMQ.Activities.Tests;

/// <summary>One queue behind the client's connection and channel interfaces. It records every call.</summary>
internal sealed class FakeRabbit
{
    internal sealed record Stored(byte[] Body, BasicProperties Properties, bool Redelivered = false, string RoutingKey = "orders");
    internal sealed record Publication(string Exchange, string RoutingKey, bool Mandatory, BasicProperties Properties, byte[] Body);

    private readonly List<string> _calls = [];
    private readonly List<Stored> _ready = [];

    internal string[] Calls { get { lock (_calls) return [.. _calls]; } }
    internal List<Publication> Published { get; } = [];
    internal List<CreateChannelOptions?> ChannelOptions { get; } = [];
    internal List<FakeChannel> Channels { get; } = [];
    internal string[] Ready { get { lock (_ready) return [.. _ready.Select(item => System.Text.Encoding.UTF8.GetString(item.Body))]; } }

    /// <summary>
    /// Runs in place of one named call and can throw or wait. Two names let the broker act on its own:
    /// "delivered" once a new consumer has all waiting messages, and "canceled" just before a consumer
    /// hears that it has ended.
    /// </summary>
    internal Func<string, FakeChannel, CancellationToken, Task> On { get; init; } = (_, _, _) => Task.CompletedTask;

    internal void Add(string body, BasicProperties? properties = null, bool redelivered = false)
    {
        lock (_ready) _ready.Add(new(System.Text.Encoding.UTF8.GetBytes(body), properties ?? new(), redelivered));
    }

    private void Record(string call) { lock (_calls) _calls.Add(call); }

    internal IConnection Connect() => Proxy.Create<IConnection>((method, arguments) =>
    {
        switch (method.Name)
        {
            case nameof(IConnection.CreateChannelAsync):
                Record("channel");
                ChannelOptions.Add((CreateChannelOptions?)arguments[0]);
                var channel = new FakeChannel(this);
                Channels.Add(channel);
                return Task.FromResult(channel.Client);
            case nameof(IConnection.CloseAsync):
                Record($"connection.close {arguments[0]} abort={arguments[3]}");
                foreach (var open in Channels) open.Return();
                return Task.CompletedTask;
            case nameof(IAsyncDisposable.DisposeAsync):
                Record("connection.dispose");
                return ValueTask.CompletedTask;
            default: throw new NotSupportedException(method.Name);
        }
    });

    internal sealed class FakeChannel
    {
        private readonly FakeRabbit _broker;
        private readonly Dictionary<ulong, Stored> _unacked = [];
        // The client calls a consumer from one loop.
        private readonly SemaphoreSlim _dispatch = new(1);
        private ulong _tag;
        private ushort _prefetch;
        private IAsyncBasicConsumer? _consumer;

        internal FakeChannel(FakeRabbit broker)
        {
            _broker = broker;
            Client = Proxy.Create<IChannel>(Invoke);
        }

        internal FakeRabbit Broker => _broker;
        internal IChannel Client { get; }
        internal ShutdownEventArgs? Closed { get; private set; }
        internal bool Consuming => _consumer != null;

        private object? Invoke(MethodInfo method, object?[] arguments) => method.Name switch
        {
            "get_IsOpen" => Closed == null,
            "get_CloseReason" => Closed,
            nameof(IChannel.BasicQosAsync) => Run($"qos {arguments[1]} global={arguments[2]}", arguments, () => _prefetch = (ushort)arguments[1]!),
            nameof(IChannel.BasicConsumeAsync) => Consume(arguments),
            nameof(IChannel.BasicCancelAsync) => Cancel(arguments),
            nameof(IChannel.BasicAckAsync) => Settle($"ack {arguments[0]} multiple={arguments[1]}", arguments, requeue: false),
            nameof(IChannel.BasicRejectAsync) => Settle($"reject {arguments[0]} requeue={arguments[1]}", arguments, (bool)arguments[1]!),
            nameof(IChannel.BasicPublishAsync) => new ValueTask(Publish(arguments)),
            nameof(IAsyncDisposable.DisposeAsync) => Dispose(),
            _ => throw new NotSupportedException(method.Name)
        };

        private async Task Run(string call, object?[] arguments, Action run)
        {
            if (Closed != null) throw new AlreadyClosedException(Closed);
            _broker.Record(call);
            await _broker.On(call.Split(' ')[0], this, (CancellationToken)arguments[^1]!);
            run();
        }

        private async Task<string> Consume(object?[] arguments)
        {
            await Run($"consume {arguments[0]} autoAck={arguments[1]}", arguments, () => { });
            _consumer = (IAsyncBasicConsumer)arguments[6]!;
            await _consumer.HandleBasicConsumeOkAsync("tag");
            await Deliver();
            await _broker.On("delivered", this, default);
            return "tag";
        }

        /// <summary>Sends waiting messages up to the prefetch count, as the broker does.</summary>
        internal async Task Deliver()
        {
            await _dispatch.WaitAsync();
            try
            {
                while (_consumer != null && _unacked.Count < _prefetch)
                {
                    Stored next;
                    lock (_broker._ready)
                    {
                        if (_broker._ready.Count == 0) return;
                        next = _broker._ready[0];
                        _broker._ready.RemoveAt(0);
                    }
                    _unacked[++_tag] = next;
                    // The client returns this buffer to a pool after the callback.
                    var buffer = next.Body.ToArray();
                    try
                    {
                        await _consumer.HandleBasicDeliverAsync("tag", _tag, next.Redelivered, "", next.RoutingKey, next.Properties, buffer);
                    }
                    catch (Exception)
                    {
                        // The client only raises an event for this error and goes on.
                    }
                    Array.Fill(buffer, (byte)'?');
                }
            }
            finally { _dispatch.Release(); }
        }

        private async Task Cancel(object?[] arguments)
        {
            await Run("cancel", arguments, () => { });
            // The client hands over earlier messages first. That can be after this call has returned.
            _ = Task.Run(async () =>
            {
                await Task.Delay(20);
                await _broker.On("canceled", this, default);
                await End(consumer => consumer.HandleBasicCancelOkAsync("tag"));
            });
        }

        /// <summary>The broker ends the consumer, for example because the queue was deleted.</summary>
        internal Task CancelByBroker() => End(consumer => consumer.HandleBasicCancelAsync("tag"));

        private async Task End(Func<IAsyncBasicConsumer, Task> tell)
        {
            await _dispatch.WaitAsync();
            try
            {
                var consumer = _consumer!;
                _consumer = null;
                await tell(consumer);
            }
            finally { _dispatch.Release(); }
        }

        /// <summary>The broker closes the channel and requeues its messages.</summary>
        internal async Task Close(ushort code, string text)
        {
            Closed = new ShutdownEventArgs(ShutdownInitiator.Peer, code, text);
            Return();
            if (_consumer != null) await _consumer.HandleChannelShutdownAsync(Client, Closed);
        }

        internal void Return()
        {
            lock (_broker._ready) _broker._ready.InsertRange(0, _unacked.Values.Select(item => item with { Redelivered = true }));
            _unacked.Clear();
        }

        private ValueTask Settle(string call, object?[] arguments, bool requeue) => new(Run(call, arguments, () =>
        {
            if (!_unacked.Remove((ulong)arguments[0]!, out var message)) throw new InvalidOperationException("Unknown tag.");
            if (requeue) lock (_broker._ready) _broker._ready.Insert(0, message with { Redelivered = true });
        }));

        private Task Publish(object?[] arguments) => Run("publish", arguments, () => _broker.Published.Add(new(
            (string)arguments[0]!, (string)arguments[1]!, (bool)arguments[2]!, (BasicProperties)arguments[3]!,
            ((ReadOnlyMemory<byte>)arguments[4]!).ToArray())));

        private ValueTask Dispose()
        {
            _broker.Record("channel.dispose");
            Closed ??= new ShutdownEventArgs(ShutdownInitiator.Application, 200, "Goodbye");
            Return();
            return ValueTask.CompletedTask;
        }
    }

    public class Proxy : DispatchProxy
    {
        private Func<MethodInfo, object?[], object?> _invoke = null!;

        internal static T Create<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
        {
            var proxy = Create<T, Proxy>();
            ((Proxy)(object)proxy)._invoke = invoke;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => _invoke(method!, arguments ?? []);
    }
}
