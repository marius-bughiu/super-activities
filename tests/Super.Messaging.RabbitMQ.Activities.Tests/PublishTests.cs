using System.Activities;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Xunit;
using static Super.Messaging.RabbitMQ.Activities.Tests.ConnectionTests;

namespace Super.Messaging.RabbitMQ.Activities.Tests;

public sealed class PublishTests
{
    private static PublishMessage Publish(string? key = null)
    {
        var headers = new Dictionary<string, string> { ["tenant"] = "a" };
        return new()
        {
            Destination = "orders", Body = new InArgument<object>(_ => "synthetic"), MessageId = "id-1",
            CorrelationId = "request-1", Key = key == null ? new InArgument<string>() : key,
            Headers = new InArgument<Dictionary<string, string>>(_ => headers)
        };
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("events", "events")]
    public void PublishIsPersistentMandatoryAndConfirmed(string? exchange, string expected)
    {
        var broker = new FakeRabbit();
        var scope = Scope(broker, Publish(), Publish());
        if (exchange != null) scope.Exchange = exchange;
        WorkflowInvoker.Invoke(scope, Job.Limit);

        // Both messages share one channel that waits for confirms.
        Assert.Equal(["channel", "publish", "publish"], broker.Calls[..3]);
        Assert.Equal(new CreateChannelOptions(true, true).ToString(), Assert.Single(broker.ChannelOptions)!.ToString());
        Assert.Equal(2, broker.Published.Count);
        var sent = broker.Published[0];
        Assert.Equal((expected, "orders", true), (sent.Exchange, sent.RoutingKey, sent.Mandatory));
        Assert.Equal("synthetic"u8.ToArray(), sent.Body);
        Assert.Equal((true, "id-1", "request-1", "text/plain; charset=utf-8"), (sent.Properties.Persistent,
            sent.Properties.MessageId, sent.Properties.CorrelationId, sent.Properties.ContentType));
        Assert.Equal("a", sent.Properties.Headers!["tenant"]);
    }

    [Fact]
    public void AMessageKeyIsRejectedBeforeANetworkCall()
    {
        var broker = new FakeRabbit();
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(Scope(broker, Publish("customer")), Job.Limit));
        Assert.Contains("RabbitMQ has no message key.", error.Message);
        Assert.DoesNotContain("channel", broker.Calls);
    }

    public static TheoryData<Exception, string> Failures => new()
    {
        { new PublishReturnException(1, "synthetic", "synthetic", "synthetic", 312, "NO_ROUTE"), "RabbitMQ found no queue for this exchange and routing key. The message was not stored. Code: NO_ROUTE." },
        { new PublishException(1, false), "RabbitMQ did not accept the message. Code: basic.nack." },
        { new AlreadyClosedException(new(ShutdownInitiator.Peer, 404, "NOT_FOUND - no exchange 'synthetic' in vhost '/'")), "RabbitMQ could not publish the message. Code: 404 NOT_FOUND." }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void AnUnconfirmedMessageFailsTheActivity(Exception failure, string message)
    {
        var broker = new FakeRabbit { On = (call, _, _) => call == "publish" ? Task.FromException(failure) : Task.CompletedTask };
        var error = Assert.Throws<BrokerException>(() => WorkflowInvoker.Invoke(Scope(broker, Publish()), Job.Limit));
        Assert.Equal(message, error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
        Assert.Empty(broker.Published);
    }

    [Fact]
    public void ALaterPublishReplacesAClosedChannelAndKeepsReceivedMessages()
    {
        var broker = new FakeRabbit
        {
            On = async (call, channel, _) =>
            {
                if (call != "publish" || channel.Closed != null || channel != channel.Broker.Channels[1]) return;
                await channel.Close(404, "NOT_FOUND - no exchange 'missing' in vhost '/'");
                throw new AlreadyClosedException(channel.Closed!);
            }
        };
        broker.Add("a");
        var messages = new Variable<BrokerMessage[]>("messages");
        var scope = Scope(broker,
            new ReceiveMessages { Source = "orders", MaxMessages = 1, Messages = messages },
            new System.Activities.Statements.TryCatch
            {
                Try = Publish(),
                Catches = { new System.Activities.Statements.Catch<BrokerException>() }
            },
            Publish(),
            new AcknowledgeMessage { Message = new InArgument<BrokerMessage>(context => messages.Get(context)[0]) });
        ((System.Activities.Statements.Sequence)scope.Body!.Handler).Variables.Add(messages);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal(3, broker.Channels.Count);
        Assert.Single(broker.Published);
        Assert.Contains("ack 1 multiple=False", broker.Calls);
        Assert.Empty(broker.Ready);
    }
}
