using System.Activities;
using System.Activities.Statements;
using RabbitMQ.Client;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.OpenTelemetry.Activities.Tests;
using Xunit;
using static Super.Messaging.RabbitMQ.Activities.Tests.ConnectionTests;

namespace Super.Messaging.RabbitMQ.Activities.Tests;

/// <summary>Runs against the container of tools/integration/rabbitmq, which has this user and virtual host.</summary>
public sealed class BrokerTests : IAsyncLifetime
{
    private const string User = "super", VirtualHost = "super-tests", Port = "SUPER_RABBITMQ_PORT";
    private static readonly string Password = Environment.GetEnvironmentVariable("SUPER_RABBITMQ_PASSWORD") ?? "";
    private static readonly int Number = int.TryParse(Environment.GetEnvironmentVariable(Port), out var port) ? port : 0;
    private readonly string _queue = "orders-" + Guid.NewGuid().ToString("N");
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task InitializeAsync()
    {
        if (Number == 0) return;
        _connection = await new ConnectionFactory
        {
            HostName = "127.0.0.1", Port = Number, UserName = User, Password = Password, VirtualHost = VirtualHost
        }.CreateConnectionAsync();
        _channel = await _connection.CreateChannelAsync();
        await DeclareAsync(_queue);
    }

    private Task DeclareAsync(string queue, int? consumerTimeout = null)
    {
        var arguments = new Dictionary<string, object?> { ["x-queue-type"] = "quorum" };
        if (consumerTimeout != null) arguments["x-consumer-timeout"] = consumerTimeout;
        return _channel!.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments);
    }

    public async Task DisposeAsync()
    {
        if (_channel != null) await _channel.DisposeAsync();
        if (_connection != null) await _connection.DisposeAsync();
    }

    private static void Run(Action<RabbitMqConnection>? configure, params Activity[] steps)
    {
        var scope = Scope(new FakeRabbit(), steps);
        scope.Connect = null;
        scope.Host = "127.0.0.1";
        scope.Port = Number;
        scope.VirtualHost = VirtualHost;
        scope.Username = User;
        scope.Password = Secret(Password);
        scope.UseTls = false;
        configure?.Invoke(scope);
        WorkflowInvoker.Invoke(scope, Job.Limit);
    }

    private Sequence Receive(int maxMessages, Action<BrokerMessage[]> use, Func<InArgument<BrokerMessage>, Activity>? settle = null,
        string? queue = null)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        var steps = new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new ReceiveMessages { Source = queue ?? _queue, MaxMessages = maxMessages, MaxWait = TimeSpan.FromSeconds(10), Messages = messages },
                new Read<BrokerMessage[]>(messages, use)
            }
        };
        if (settle != null) steps.Activities.Add(settle(new(context => messages.Get(context)[0])));
        return steps;
    }

    private PublishMessage Publish(string body, string? queue = null) => new()
    {
        Destination = queue ?? _queue, Body = new InArgument<object>(_ => body), MessageId = "id-" + body
    };

    [IntegrationFact(Port)]
    public void UnsettledAndAbandonedMessagesAreRedelivered()
    {
        Run(null, Publish("a"), Publish("b"), Publish("c"),
            Receive(2, messages => Assert.Equal(["a", "b"], messages.Select(message => message.Text)),
                first => new AcknowledgeMessage { Message = first }));
        // The acknowledged message is gone. RabbitMQ takes a moment to return the open one, so the order can vary.
        var seen = new List<BrokerMessage>();
        Run(null, Receive(1, seen.AddRange), Receive(1, seen.AddRange),
            new AbandonMessage { Message = new(_ => seen.Single(message => message.Text == "b")) });
        Assert.Equal([("b", "id-b", true), ("c", "id-c", false)],
            seen.OrderBy(message => message.Text).Select(message => (message.Text, message.MessageId!, message.Redelivered)));
        seen.Clear();
        Run(null, Receive(1, seen.AddRange), Receive(1, seen.AddRange));
        var abandoned = Assert.Single(seen, message => message.Text == "b");
        Assert.True(abandoned.Redelivered);
        Assert.True(abandoned.DeliveryCount >= 2, $"The delivery count was {abandoned.DeliveryCount}.");
    }

    [IntegrationFact(Port)]
    public async Task AMessageThatStaysOpenForTooLongComesBack()
    {
        // The broker's default is 30 minutes. It counts from the delivery.
        var queue = _queue + "-impatient";
        await DeclareAsync(queue, consumerTimeout: 3000);
        var error = Assert.Throws<BrokerException>(() => Run(null, Publish("a", queue),
            Receive(1, messages => Assert.Single(messages), first => new Sequence
            {
                Activities = { new Delay { Duration = TimeSpan.FromSeconds(10) }, new AcknowledgeMessage { Message = first } }
            }, queue)));
        Assert.Equal("406 PRECONDITION_FAILED", error.Code);
        Run(null, Receive(1, messages => Assert.Equal("a", Assert.Single(messages).Text), queue: queue));
    }

    [IntegrationFact(Port)]
    public async Task ADeadLetterCopyCarriesTheReason()
    {
        var failed = _queue + "-failed";
        await _channel!.ExchangeDeclareAsync(failed, ExchangeType.Fanout, durable: true, autoDelete: false);
        await DeclareAsync(failed);
        await _channel.QueueBindAsync(failed, failed, "");
        Run(scope => scope.DeadLetterExchange = failed, Publish("a"),
            Receive(1, messages => Assert.Single(messages),
                first => new DeadLetterMessage { Message = first, Reason = "InvalidOrder", Description = "No customer" }));

        var copy = await _channel.BasicGetAsync(failed, autoAck: true);
        Assert.Equal("a"u8.ToArray(), copy!.Body.ToArray());
        Assert.Equal("id-a", copy.BasicProperties.MessageId);
        Assert.Equal("InvalidOrder"u8.ToArray(), copy.BasicProperties.Headers!["dead-letter-reason"]);
        Assert.Equal("No customer"u8.ToArray(), copy.BasicProperties.Headers["dead-letter-description"]);
        Assert.Null(await _channel.BasicGetAsync(_queue, autoAck: true));
    }

    [IntegrationFact(Port)]
    public void TheBrokersErrorNamesTheProblem()
    {
        void Check(string code, Action run)
        {
            var error = Assert.Throws<BrokerException>(run);
            Assert.Equal(code, error.Code);
            Assert.DoesNotContain("synthetic", error.ToString());
            Assert.DoesNotContain(_queue, error.ToString());
        }
        Check("NO_ROUTE", () => Run(null, new PublishMessage { Destination = _queue + "-missing", Body = new InArgument<object>(_ => "a") }));
        Check("404 NOT_FOUND", () => Run(null, new ReceiveMessages { Source = _queue + "-missing" }));
        Check("404 NOT_FOUND", () => Run(scope => scope.Exchange = _queue + "-missing", Publish("a")));
        Check("ACCESS_REFUSED", () => Run(scope => scope.Password = Secret("synthetic-wrong")));
        // The client does not wait for this answer when it connects. The first operation reports it.
        Check("530 NOT_ALLOWED", () => Run(scope => scope.VirtualHost = "missing", Publish("a")));
    }
}
