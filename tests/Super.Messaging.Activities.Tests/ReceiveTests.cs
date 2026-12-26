using System.Activities;
using System.Activities.Statements;
using Xunit;
using Parallel = System.Activities.Statements.Parallel;

namespace Super.Messaging.Activities.Tests;

public sealed class ReceiveTests
{
    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

    /// <summary>Opens a connection, runs the steps and returns the messages that Receive Messages delivered.</summary>
    private static BrokerMessage[] Run(FakeBroker broker, int maxMessages, Func<Variable<BrokerMessage[]>, Activity[]>? then = null)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        BrokerMessage[] received = [];
        var root = new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new FakeConnection(broker,
                [
                    new ReceiveMessages { Source = "orders", MaxMessages = maxMessages, MaxWait = ShortWait, Messages = messages },
                    .. then?.Invoke(messages) ?? []
                ]),
                new Read<BrokerMessage[]>(messages, value => received = value)
            }
        };
        WorkflowInvoker.Invoke(root, Job.Limit);
        return received;
    }

    private static Activity Settle(Variable<BrokerMessage[]> messages, int index, Func<InArgument<BrokerMessage>, Activity> create) =>
        create(new InArgument<BrokerMessage>(context => messages.Get(context)[index]));

    private static Activity Acknowledge(Variable<BrokerMessage[]> messages, int index) =>
        Settle(messages, index, message => new AcknowledgeMessage { Message = message });

    [Fact]
    public void ReturnsAtMostTheRequestedNumberAndRedeliversWhatWasNotAcknowledged()
    {
        var broker = FakeBroker.With("a", "b", "c", "d");
        var first = Run(broker, 3, messages => [Acknowledge(messages, 0), Acknowledge(messages, 2)]);
        Assert.Equal(["a", "b", "c"], first.Select(message => message.Text));
        Assert.Equal(["b", "d"], broker.Waiting);

        var second = Run(broker, 10, messages => [Acknowledge(messages, 0), Acknowledge(messages, 1)]);
        Assert.Equal(["b", "d"], second.Select(message => message.Text));
        Assert.Equal([(2, true), (1, false)], second.Select(message => (message.DeliveryCount!.Value, message.Redelivered)));
        Assert.Empty(broker.Waiting);
        Assert.Equal(["open", "receive", "acknowledge", "acknowledge", "close", "open", "receive", "acknowledge",
            "acknowledge", "close"], broker.Calls);
    }

    [Fact]
    public void AnEmptySourceReturnsNoMessagesAfterTheMaximumWait()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(Run(new FakeBroker(), 5));
        Assert.InRange(watch.Elapsed, ShortWait - TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void AbandonedMessagesComeBackAndDeadLettersKeepTheirReason()
    {
        var broker = FakeBroker.With("a", "b", "c");
        Run(broker, 3, messages =>
        [
            Settle(messages, 0, message => new AbandonMessage { Message = message }),
            Settle(messages, 1, message => new DeadLetterMessage { Message = message, Reason = "InvalidOrder", Description = "No customer" }),
            Settle(messages, 2, message => new DeadLetterMessage { Message = message, Reason = "Expired" })
        ]);
        Assert.Equal(["a"], broker.Waiting);
        Assert.Equal([("b", "InvalidOrder", "No customer"), ("c", "Expired", null)],
            broker.DeadLetters.Select(item => (item.Message.Text, item.Reason, item.Description)));
    }

    [Fact]
    public void ASecondSettlementFailsBeforeTheProviderIsCalled()
    {
        var broker = FakeBroker.With("a");
        var error = Assert.Throws<InvalidOperationException>(() => Run(broker, 1, messages =>
            [Acknowledge(messages, 0), Settle(messages, 0, message => new AbandonMessage { Message = message })]));
        Assert.StartsWith("Abandon Message cannot settle this message.", error.Message);
        Assert.Equal(["open", "receive", "acknowledge", "close"], broker.Calls);
    }

    [Fact]
    public void AMessageCannotBeSettledAfterItsScopeOrThroughAnotherOne()
    {
        var broker = FakeBroker.With("a");
        var kept = Assert.Single(Run(broker, 1));
        // The payload is still readable. Only the link to the broker is gone.
        Assert.Equal("a", kept.Text);

        var message = new InArgument<BrokerMessage>(_ => kept);
        var outside = Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(new AcknowledgeMessage { Message = message }));
        Assert.StartsWith("Acknowledge Message has no open connection. Place it inside a connection scope", outside.Message);

        message = new InArgument<BrokerMessage>(_ => kept);
        var other = Assert.Throws<InvalidOperationException>(() =>
            WorkflowInvoker.Invoke(new FakeConnection(broker, new AcknowledgeMessage { Message = message })));
        Assert.Contains("another connection scope", other.Message);
        Assert.Equal(["a"], broker.Waiting);
        Assert.DoesNotContain("acknowledge", broker.Calls);
    }

    [Fact]
    public void NestedScopesUseTheInnermostConnection()
    {
        BrokerMessage[] received = [];
        var outer = FakeBroker.With("outer");
        var inner = FakeBroker.With("inner");
        var messages = new Variable<BrokerMessage[]>("messages");
        Activity Acknowledged(string expected) => new Sequence
        {
            Activities =
            {
                new Read<BrokerMessage[]>(messages, value => received = value),
                new AcknowledgeMessage { Message = new InArgument<BrokerMessage>(context =>
                    messages.Get(context).Single(message => message.Text == expected)) }
            }
        };
        ReceiveMessages Receive() => new() { Source = "orders", MaxWait = ShortWait, Messages = messages };
        WorkflowInvoker.Invoke(new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new FakeConnection(outer, new FakeConnection(inner, Receive(), Acknowledged("inner")), Receive(), Acknowledged("outer"))
            }
        }, Job.Limit);
        Assert.Equal("outer", Assert.Single(received).Text);
        Assert.Empty(outer.Waiting);
        Assert.Empty(inner.Waiting);
    }

    [Fact]
    public void AFailedSettlementCanBeRetriedInsideTheScope()
    {
        var attempts = 0;
        var broker = new FakeBroker
        {
            Before = (call, _) => call == "acknowledge" && ++attempts == 1
                ? Task.FromException(new BrokerException("Fake broker lost the connection.", "Lost")) : Task.CompletedTask
        };
        broker.Add("a");
        Run(broker, 1, messages =>
        [
            new TryCatch
            {
                Try = Acknowledge(messages, 0),
                Catches = { new Catch<BrokerException> { Action = new() { Handler = Acknowledge(messages, 0) } } }
            }
        ]);
        Assert.Equal(2, attempts);
        Assert.Empty(broker.Waiting);
    }

    [Fact]
    public void PeekLeavesMessagesInPlaceAndTheResultCannotBeSettled()
    {
        var broker = FakeBroker.With("a", "b", "c");
        var messages = new Variable<BrokerMessage[]>("messages");
        BrokerMessage[] peeked = [];
        var error = Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new FakeConnection(broker, new PeekMessages { Source = "orders", MaxMessages = 2, Messages = messages },
                    new Read<BrokerMessage[]>(messages, value => peeked = value), Acknowledge(messages, 0))
            }
        }, Job.Limit));
        Assert.Contains("was only peeked", error.Message);
        Assert.Equal(["a", "b"], peeked.Select(message => message.Text));
        Assert.Equal(["a", "b", "c"], broker.Waiting);
    }

    [Fact]
    public void ParallelBranchesShareTheConnectionOneCallAtATime()
    {
        int running = 0, most = 0;
        var broker = new FakeBroker
        {
            Before = async (_, token) =>
            {
                most = Math.Max(most, Interlocked.Increment(ref running));
                await Task.Delay(20, token);
                Interlocked.Decrement(ref running);
            }
        };
        for (var i = 0; i < 6; i++) broker.Add($"m{i}");
        Run(broker, 6, messages =>
        {
            var branches = new Parallel();
            for (var i = 0; i < 6; i++) branches.Branches.Add(Acknowledge(messages, i));
            return [branches];
        });
        Assert.Empty(broker.Waiting);
        Assert.Equal(1, most);
    }

    [Theory]
    [InlineData(BrokerCapabilities.Publish, "Publish Message")]
    [InlineData(BrokerCapabilities.Receive, "Receive Messages")]
    [InlineData(BrokerCapabilities.Peek, "Peek Messages")]
    [InlineData(BrokerCapabilities.Acknowledge, "Acknowledge Message")]
    [InlineData(BrokerCapabilities.Abandon, "Abandon Message")]
    [InlineData(BrokerCapabilities.DeadLetter, "Dead-letter Message")]
    public void AnUnsupportedOperationFailsBeforeTheProviderIsCalled(BrokerCapabilities missing, string title)
    {
        var message = new InArgument<BrokerMessage>(_ => new BrokerMessage(new byte[1]));
        Activity step = missing switch
        {
            BrokerCapabilities.Publish => new PublishMessage { Destination = "orders", Body = new InArgument<object>(_ => "a") },
            BrokerCapabilities.Receive => new ReceiveMessages { Source = "orders" },
            BrokerCapabilities.Peek => new PeekMessages { Source = "orders" },
            BrokerCapabilities.Acknowledge => new AcknowledgeMessage { Message = message },
            BrokerCapabilities.Abandon => new AbandonMessage { Message = message },
            _ => new DeadLetterMessage { Message = message, Reason = "InvalidOrder" }
        };
        var broker = new FakeBroker { Capabilities = FakeBroker.Everything & ~missing };
        var error = Assert.Throws<NotSupportedException>(() => WorkflowInvoker.Invoke(new FakeConnection(broker, step), Job.Limit));
        Assert.Equal($"Fake broker does not support {title}." +
            (missing == BrokerCapabilities.Peek ? " Receive the message instead." : ""), error.Message);
        Assert.Equal(["open", "close"], broker.Calls);
    }

    [Fact]
    public async Task ASessionThatDeclaresAnOperationWithoutImplementingItStillFails()
    {
        await using var session = new Bare();
        var delivery = new BrokerDelivery(new BrokerMessage([]));
        Assert.Null(session.GetAlternative(BrokerCapabilities.Peek));
        Assert.Throws<NotSupportedException>(() => { _ = session.PublishAsync("a", delivery.Message, default); });
        Assert.Throws<NotSupportedException>(() => { _ = session.ReceiveAsync("a", 1, ShortWait, default); });
        Assert.Throws<NotSupportedException>(() => { _ = session.AcknowledgeAsync(delivery, default); });
        Assert.Throws<NotSupportedException>(() => { _ = session.AbandonAsync(delivery, default); });
        Assert.Throws<NotSupportedException>(() => { _ = session.DeadLetterAsync(delivery, "a", null, default); });
        Assert.Throws<NotSupportedException>(() => { _ = session.PeekAsync("a", 1, default); });
    }

    private sealed class Bare() : BrokerSession("Bare", FakeBroker.Everything)
    {
        public override ValueTask DisposeAsync() => default;
    }

    [Theory]
    [InlineData(0, 1000, 1000, "orders", "MaxMessages")]
    [InlineData(1001, 1000, 1000, "orders", "MaxMessages")]
    [InlineData(1, 0, 1000, "orders", "MaxWait")]
    [InlineData(1, 86400001, 1000, "orders", "MaxWait")]
    [InlineData(1, 1000, 0, "orders", "Timeout")]
    [InlineData(1, 1000, 1000, " ", "Source")]
    public void InvalidArgumentsNameThePropertyBeforeAnyCall(int maxMessages, int wait, int timeout, string source, string name)
    {
        var broker = new FakeBroker();
        var root = new FakeConnection(broker, new ReceiveMessages
        {
            Source = source, MaxMessages = maxMessages, MaxWait = TimeSpan.FromMilliseconds(wait)
        }) { Timeout = TimeSpan.FromMilliseconds(timeout) };
        var error = Assert.ThrowsAny<ArgumentException>(() => WorkflowInvoker.Invoke(root, Job.Limit));
        Assert.Equal(name, error.ParamName);
        Assert.Contains($"Set {name}", error.Message);
        Assert.DoesNotContain("receive", broker.Calls);
        // The connection still closes after a mistake inside it, and never opens after one on the scope.
        Assert.Equal(name == "Timeout" ? [] : ["open", "close"], broker.Calls);
    }

    [Fact]
    public void AMissingMessageIsReportedByName()
    {
        var error = Assert.Throws<ArgumentNullException>(() => WorkflowInvoker.Invoke(new FakeConnection(new FakeBroker(),
            new AcknowledgeMessage { Message = new InArgument<BrokerMessage>(_ => null!) }), Job.Limit));
        Assert.Equal("Message", error.ParamName);
    }
}
