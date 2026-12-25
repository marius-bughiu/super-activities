using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Xunit;
using static Super.Messaging.RabbitMQ.Activities.Tests.ConnectionTests;
using Activity = System.Activities.Activity;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Messaging.RabbitMQ.Activities.Tests;

public sealed class ReceiveTests
{
    private static BrokerMessage[] Receive(FakeRabbit broker, int maxMessages = 10, TimeSpan? maxWait = null,
        Func<Variable<BrokerMessage[]>, Activity>? then = null, string? deadLetterExchange = null)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        BrokerMessage[] received = [];
        var scope = Scope(broker,
            new ReceiveMessages
            {
                Source = "orders", MaxMessages = maxMessages, MaxWait = maxWait ?? TimeSpan.FromSeconds(10), Messages = messages
            },
            new Read<BrokerMessage[]>(messages, value => received = value),
            then?.Invoke(messages) ?? new Sequence());
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        if (deadLetterExchange != null) scope.DeadLetterExchange = deadLetterExchange;
        WorkflowInvoker.Invoke(scope, Job.Limit);
        return received;
    }

    private static InArgument<BrokerMessage> First(Variable<BrokerMessage[]> messages) => new(context => messages.Get(context)[0]);

    [Fact]
    public void TheBrokerSendsNoMoreThanRequestedAndTheRestStaysInTheQueue()
    {
        var broker = new FakeRabbit();
        foreach (var body in new[] { "a", "b", "c" }) broker.Add(body);
        Assert.Equal(["a", "b"], Receive(broker, maxMessages: 2).Select(message => message.Text));
        Assert.Equal(["channel", "qos 2 global=False", "consume orders autoAck=False", "cancel"], broker.Calls[..4]);
        // Nothing was settled, so everything is back.
        Assert.Equal(["a", "b", "c"], broker.Ready);
    }

    [Fact]
    public void AnEmptyQueueWaitsAsLongAsAskedAndABusyOneDoesNot()
    {
        var watch = Stopwatch.StartNew();
        Assert.Empty(Receive(new FakeRabbit(), maxWait: TimeSpan.FromMilliseconds(400)));
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(390), TimeSpan.FromSeconds(20));

        var broker = new FakeRabbit();
        broker.Add("a");
        watch.Restart();
        Assert.Single(Receive(broker, maxWait: TimeSpan.FromMinutes(10)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
    }

    // New messages arrive without the pause that marks an empty queue.
    private static FakeRabbit Busy()
    {
        var broker = new FakeRabbit
        {
            On = (call, channel, token) =>
            {
                if (call == "delivered") _ = Task.Run(async () =>
                {
                    for (; channel.Consuming; await Task.Delay(20))
                    {
                        channel.Broker.Add("next");
                        await channel.Deliver();
                    }
                }, token);
                return Task.CompletedTask;
            }
        };
        broker.Add("first");
        return broker;
    }

    [Fact]
    public void ASteadyFlowDoesNotDelayAReceive()
    {
        var watch = Stopwatch.StartNew();
        Assert.NotEmpty(Receive(Busy(), maxMessages: 1000, maxWait: TimeSpan.FromMinutes(10)));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public void ASteadyFlowDoesNotExtendTheMaximumWait()
    {
        // 30 to 50 messages arrive in a second, which is the limit for filling a batch.
        Assert.InRange(Receive(Busy(), maxMessages: 1000, maxWait: TimeSpan.FromMilliseconds(1)).Length, 1, 25);
    }

    [Fact]
    public void AMessageThatArrivesDuringTheCancellationIsReturnedToo()
    {
        var broker = new FakeRabbit
        {
            On = async (call, channel, _) =>
            {
                if (call != "canceled") return;
                channel.Broker.Add("late");
                await channel.Deliver();
            }
        };
        Assert.Equal(["late"], Receive(broker, maxWait: TimeSpan.FromMilliseconds(50)).Select(message => message.Text));
    }

    [Fact]
    public void PropertiesAndScalarHeadersBecomeText()
    {
        var broker = new FakeRabbit();
        broker.Add("a", new BasicProperties
        {
            MessageId = "id-1", CorrelationId = "request-1", ContentType = "application/json",
            Headers = new Dictionary<string, object?>
            {
                ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"u8.ToArray(),
                ["count"] = 3L, ["ratio"] = 1.5, ["flag"] = true, ["text"] = "plain", ["time"] = new AmqpTimestamp(1700000000),
                ["empty"] = null, ["x-death"] = new List<object?> { new Dictionary<string, object?>() },
                ["x-dotnet-pub-seq-no"] = "7"u8.ToArray(), ["x-delivery-count"] = 2L
            }
        }, redelivered: true);
        broker.Add("b");
        var messages = Receive(broker);
        var first = messages[0];
        Assert.Equal(("id-1", "request-1", "application/json", "orders", "orders", 3, true), (first.MessageId,
            first.CorrelationId, first.ContentType, first.Key, first.Source, first.DeliveryCount, first.Redelivered));
        Assert.Equal(new Dictionary<string, string>
        {
            ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            ["count"] = "3", ["ratio"] = "1.5", ["flag"] = "true", ["text"] = "plain", ["time"] = "1700000000",
            ["x-delivery-count"] = "2"
        }, first.Headers);
        // The broker sent no counter, so none is reported.
        Assert.Null(messages[1].DeliveryCount);
        Assert.False(messages[1].Redelivered);
        Assert.Null(messages[1].MessageId);
    }

    [Theory]
    [InlineData(0L, 1)]
    [InlineData(2147483646L, int.MaxValue)]
    [InlineData(2147483647L, null)]
    [InlineData(1L << 40, null)]
    [InlineData(-1L, null)]
    [InlineData(double.NaN, null)]
    [InlineData("2", null)]
    public void APublishersCounterCannotHideTheMessage(object counter, int? deliveries)
    {
        // A classic queue passes on whatever the publisher has put into this header.
        var broker = new FakeRabbit();
        broker.Add("a", new BasicProperties { Headers = new Dictionary<string, object?> { ["x-delivery-count"] = counter } });
        Assert.Equal(deliveries, Assert.Single(Receive(broker)).DeliveryCount);
    }

    private sealed class Unreadable : IFormattable
    {
        public string ToString(string? format, IFormatProvider? provider) => throw new FormatException("synthetic");
    }

    [Fact]
    public void AnUnreadableMessageFailsInsteadOfLookingLikeAnEmptyQueue()
    {
        var broker = new FakeRabbit();
        broker.Add("a");
        broker.Add("b", new BasicProperties { Headers = new Dictionary<string, object?> { ["broken"] = new Unreadable() } });
        var watch = Stopwatch.StartNew();
        var error = Assert.Throws<BrokerException>(() => Receive(broker, maxWait: TimeSpan.FromMinutes(10)));
        Assert.Equal("RabbitMQ could not receive messages. Code: FormatException.", error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
        Assert.Equal(["a", "b"], broker.Ready);
    }

    [Fact]
    public void AcknowledgeAndAbandonUseTheDeliveryTag()
    {
        var broker = new FakeRabbit();
        broker.Add("a");
        Receive(broker, then: messages => new AcknowledgeMessage { Message = First(messages) });
        Assert.Contains("ack 1 multiple=False", broker.Calls);
        Assert.Empty(broker.Ready);

        broker = new FakeRabbit();
        broker.Add("a");
        Receive(broker, then: messages => new AbandonMessage { Message = First(messages) });
        Assert.Contains("reject 1 requeue=True", broker.Calls);
        Assert.Equal(["a"], broker.Ready);
    }

    [Fact]
    public void DeadLetterPublishesACopyWithTheReasonBeforeItAcknowledges()
    {
        var broker = new FakeRabbit();
        broker.Add("synthetic", new BasicProperties
        {
            MessageId = "id-1", UserId = "publisher", Expiration = "1000", Priority = 3, Headers = new Dictionary<string, object?>
            {
                ["tenant"] = "a"u8.ToArray(), ["count"] = 3L, ["dead-letter-description"] = "from an earlier round",
                ["x-delivery-count"] = 2L, ["x-acquired-count"] = 4L
            }
        });
        Receive(broker, deadLetterExchange: "failed", then: messages =>
            new DeadLetterMessage { Message = First(messages), Reason = "InvalidOrder" });

        Assert.Equal(["channel", "publish", "ack 1 multiple=False"], broker.Calls[4..7]);
        Assert.Empty(broker.Ready);
        var copy = Assert.Single(broker.Published);
        Assert.Equal(("failed", "orders", true), (copy.Exchange, copy.RoutingKey, copy.Mandatory));
        Assert.Equal("synthetic"u8.ToArray(), copy.Body);
        Assert.Equal(("id-1", 3, true), (copy.Properties.MessageId, copy.Properties.Priority, copy.Properties.Persistent));
        Assert.False(copy.Properties.IsUserIdPresent());
        Assert.False(copy.Properties.IsExpirationPresent());
        Assert.Equal("InvalidOrder", copy.Properties.Headers!["dead-letter-reason"]);
        Assert.Equal("orders", copy.Properties.Headers["dead-letter-source"]);
        // The original header types survive. An old description does not belong to the new reason, and the
        // counters of this queue do not belong to the next one.
        Assert.Equal(3L, copy.Properties.Headers["count"]);
        Assert.Equal(["count", "dead-letter-reason", "dead-letter-source", "tenant"], copy.Properties.Headers.Keys.Order());

        broker.Add("b");
        Receive(broker, deadLetterExchange: "failed", then: messages =>
            new DeadLetterMessage { Message = First(messages), Reason = "InvalidOrder", Description = "No customer" });
        Assert.Equal("No customer", broker.Published[1].Properties.Headers!["dead-letter-description"]);
    }

    [Fact]
    public void AFailedDeadLetterCopyKeepsTheOriginal()
    {
        var broker = new FakeRabbit
        {
            On = (call, _, _) => call == "publish"
                ? Task.FromException(new PublishReturnException(1, "synthetic", "failed", "orders", 312, "NO_ROUTE")) : Task.CompletedTask
        };
        broker.Add("a");
        var error = Assert.Throws<BrokerException>(() => Receive(broker, deadLetterExchange: "failed", then: messages =>
            new DeadLetterMessage { Message = First(messages), Reason = "InvalidOrder" }));
        Assert.Equal("NO_ROUTE", error.Code);
        Assert.DoesNotContain(broker.Calls, call => call.StartsWith("ack"));
        Assert.Equal(["a"], broker.Ready);
    }

    [Theory]
    [InlineData(false, "RabbitMQ does not support Dead-letter Message. Set Dead-letter exchange on RabbitMQ Connection to an existing exchange with a bound queue.")]
    [InlineData(true, "RabbitMQ does not support Peek Messages. Receive the message and use Abandon Message to return it.")]
    public void UnsupportedOperationsFailBeforeANetworkCall(bool peek, string message)
    {
        var broker = new FakeRabbit();
        broker.Add("a");
        var error = Assert.Throws<NotSupportedException>(() => Receive(broker, then: messages => peek
            ? new PeekMessages { Source = "orders" }
            : new DeadLetterMessage { Message = First(messages), Reason = "InvalidOrder" }));
        Assert.Equal(message, error.Message);
        Assert.Equal(["channel", "qos 10 global=False", "consume orders autoAck=False", "cancel",
            "connection.close 200 abort=True", "connection.dispose"], broker.Calls);
        Assert.Equal(["a"], broker.Ready);
    }

    [Fact]
    public void AMissingQueueNamesTheBrokersErrorOnly()
    {
        var broker = new FakeRabbit
        {
            On = async (call, channel, _) =>
            {
                if (call != "consume") return;
                await channel.Close(404, "NOT_FOUND - no queue 'synthetic' in vhost '/'");
                throw new OperationInterruptedException(channel.Closed!);
            }
        };
        var error = Assert.Throws<BrokerException>(() => Receive(broker));
        Assert.Equal("RabbitMQ could not receive messages. Code: 404 NOT_FOUND.", error.Message);
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void AFailedReceiveGivesBackTheOpenMessagesOfAnEarlierOne()
    {
        var broker = new FakeRabbit
        {
            On = async (call, channel, _) =>
            {
                if (call != "consume" || channel.Broker.Calls[^1] != "consume missing autoAck=False") return;
                await channel.Close(404, "NOT_FOUND - no queue 'missing' in vhost '/'");
                throw new OperationInterruptedException(channel.Closed!);
            }
        };
        broker.Add("a");
        var error = Assert.Throws<BrokerException>(() => Receive(broker, then: messages => new Sequence
        {
            Activities =
            {
                new TryCatch { Try = new ReceiveMessages { Source = "missing" }, Catches = { new Catch<BrokerException>() } },
                new AcknowledgeMessage { Message = First(messages) }
            }
        }));
        Assert.Equal("RabbitMQ closed the channel that delivered this message and will deliver it again. Code: 404 NOT_FOUND.", error.Message);
        Assert.Equal(["a"], broker.Ready);
    }

    // Lets the broker act on its own while Receive Messages waits.
    private static FakeRabbit DuringTheWait(Func<FakeRabbit.FakeChannel, Task> act) => new()
    {
        On = (call, channel, token) =>
        {
            if (call == "delivered") _ = Task.Run(async () => { await Task.Delay(50); await act(channel); }, token);
            return Task.CompletedTask;
        }
    };

    [Fact]
    public void AClosedChannelDuringTheWaitFailsInsteadOfLookingEmpty()
    {
        var broker = DuringTheWait(channel => channel.Close(406, "PRECONDITION_FAILED - synthetic"));
        var error = Assert.Throws<BrokerException>(() => Receive(broker, maxWait: TimeSpan.FromMinutes(10)));
        Assert.Equal("RabbitMQ closed the channel while receiving. Code: 406 PRECONDITION_FAILED.", error.Message);
    }

    [Fact]
    public void ADeletedQueueFailsInsteadOfLookingEmpty()
    {
        var broker = DuringTheWait(channel => channel.CancelByBroker());
        var error = Assert.Throws<BrokerException>(() => Receive(broker, maxWait: TimeSpan.FromMinutes(10)));
        Assert.Equal("RabbitMQ canceled the consumer. The queue may have been deleted.", error.Message);
    }

    [Fact]
    public void MessagesThatArrivedBeforeTheQueueWasDeletedAreReturned()
    {
        var broker = new FakeRabbit
        {
            On = (call, channel, _) => call == "delivered" ? channel.CancelByBroker() : Task.CompletedTask
        };
        broker.Add("a");
        Assert.Single(Receive(broker));
        // The broker has already ended the consumer.
        Assert.DoesNotContain("cancel", broker.Calls);
    }

    [Fact]
    public void ACanceledReceiveReturnsItsMessagesWhileTheScopeGoesOn()
    {
        var broker = new FakeRabbit();
        broker.Add("a");
        broker = Stalling(broker);
        var scope = Scope(broker,
            new Parallel
            {
                CompletionCondition = true,
                Branches =
                {
                    new ReceiveMessages { Source = "orders", MaxWait = TimeSpan.FromMinutes(10) },
                    // Long enough for the first branch to reach the stalled call.
                    new Delay { Duration = TimeSpan.FromSeconds(1) }
                }
            },
            new ReceiveMessages { Source = "orders", MaxMessages = 1 });
        WorkflowInvoker.Invoke(scope, Job.Limit);
        // The stalled channel is closed before a new one receives the same message again.
        Assert.Equal(["channel", "qos 10 global=False", "consume orders autoAck=False", "cancel", "channel.dispose",
            "channel", "qos 1 global=False", "consume orders autoAck=False", "cancel"], broker.Calls[..9]);
        Assert.Equal(["a"], broker.Ready);
    }

    // The first channel never answers the consumer cancellation.
    private static FakeRabbit Stalling(FakeRabbit source)
    {
        var broker = new FakeRabbit
        {
            On = (call, channel, token) => call == "cancel" && channel == channel.Broker.Channels[0]
                ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask
        };
        foreach (var body in source.Ready) broker.Add(body);
        return broker;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettlingOnAClosedChannelFailsAndSendsNoCopy(bool deadLetter)
    {
        var broker = new FakeRabbit();
        broker.Add("a");
        var error = Assert.Throws<BrokerException>(() => Receive(broker, deadLetterExchange: "failed", then: messages => new Sequence
        {
            Activities =
            {
                new Step(() => broker.Channels[0].Close(406, "PRECONDITION_FAILED - delivery acknowledgement timed out").GetAwaiter().GetResult()),
                deadLetter ? new DeadLetterMessage { Message = First(messages), Reason = "InvalidOrder" }
                    : new AcknowledgeMessage { Message = First(messages) }
            }
        }));
        Assert.Equal("RabbitMQ closed the channel that delivered this message and will deliver it again. " +
            "Code: 406 PRECONDITION_FAILED.", error.Message);
        Assert.Empty(broker.Published);
        Assert.Equal(["a"], broker.Ready);
    }
}
