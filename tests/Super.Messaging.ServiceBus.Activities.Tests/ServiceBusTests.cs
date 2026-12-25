using System.Activities;
using System.Activities.Statements;
using System.Security;
using Azure.Messaging.ServiceBus;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.Messaging.ServiceBus.Activities.ViewModels;
using Xunit;
using static Super.Messaging.Activities.Tests.Designer;
using static Super.Messaging.ServiceBus.Activities.Tests.FakeServiceBus;

namespace Super.Messaging.ServiceBus.Activities.Tests;

public sealed class ServiceBusTests
{
    private static BrokerMessage[] Receive(FakeServiceBus bus, Func<Variable<BrokerMessage[]>, Activity>? then = null,
        Action<ServiceBusConnection>? configure = null, string source = "orders", int maxMessages = 10)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        BrokerMessage[] received = [];
        var scope = bus.Scope(
            new ReceiveMessages { Source = source, MaxMessages = maxMessages, MaxWait = TimeSpan.FromSeconds(5), Messages = messages },
            new Read<BrokerMessage[]>(messages, value => received = value),
            then?.Invoke(messages) ?? new Sequence());
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        configure?.Invoke(scope);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        return received;
    }

    private static InArgument<BrokerMessage> First(Variable<BrokerMessage[]> messages) => new(context => messages.Get(context)[0]);

    [Fact]
    public void PublishMapsTheMessageAndUsesTheKeyAsTheSession()
    {
        var bus = new FakeServiceBus();
        var headers = new Dictionary<string, string> { ["tenant"] = "a" };
        PublishMessage Publish(string body, string? key) => new()
        {
            Destination = "orders", Body = new InArgument<object>(_ => body), MessageId = "id-" + body, CorrelationId = "request-1",
            Key = key == null ? new InArgument<string>() : key, Headers = new InArgument<Dictionary<string, string>>(_ => headers)
        };
        WorkflowInvoker.Invoke(bus.Scope(Publish("a", "customer-7"), Publish("b", null)), Job.Limit);

        Assert.Equal(["sender orders", "send", "send", "client.dispose"], bus.Calls);
        var first = bus.Sent[0];
        Assert.Equal(("a", "id-a", "request-1", "text/plain; charset=utf-8", "customer-7"),
            (first.Body.ToString(), first.MessageId, first.CorrelationId, first.ContentType, first.SessionId));
        Assert.Equal("a", first.ApplicationProperties["tenant"]);
        Assert.Null(bus.Sent[1].SessionId);
    }

    [Theory]
    [InlineData("orders", "orders None")]
    [InlineData("events/Subscriptions/billing", "events/Subscriptions/billing None")]
    [InlineData("orders/$DeadLetterQueue", "orders DeadLetter")]
    [InlineData("events/subscriptions/billing/$deadletterqueue", "events/subscriptions/billing DeadLetter")]
    public void ASourceIsAQueueASubscriptionOrADeadLetterQueue(string source, string expected)
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(Message("a"));
        var message = Assert.Single(Receive(bus, source: source));
        Assert.Equal($"receiver {expected} PeekLock prefetch=0", bus.Calls[0]);
        Assert.Equal("receive 10 00:00:05", bus.Calls[1]);
        Assert.Equal(source, message.Source);
    }

    [Fact]
    public void ReceivedPropertiesBecomeTextAndTheCountIsReported()
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(Message("a", deliveries: 3, properties: new Dictionary<string, object>
        {
            ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            ["count"] = 3L, ["ratio"] = 1.5, ["flag"] = true, ["at"] = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            ["binary"] = "text from Go €"u8.ToArray(),
            ["DeadLetterReason"] = "InvalidOrder"
        }));
        bus.Ready.Enqueue(Message("b", "id-2"));
        bus.Ready.Enqueue(ServiceBusModelFactory.ServiceBusReceivedMessage(BinaryData.FromString("c"), sessionId: "customer-7",
            deliveryCount: 1, lockedUntil: DateTimeOffset.UtcNow.AddMinutes(5)));
        var messages = Receive(bus);
        var first = messages[0];
        Assert.Equal(("a", "id-1", "request-1", "text/plain", 3, true, null), (first.Text, first.MessageId, first.CorrelationId,
            first.ContentType, first.DeliveryCount, first.Redelivered, first.Key));
        Assert.Equal(new Dictionary<string, string>
        {
            ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            ["count"] = "3", ["ratio"] = "1.5", ["flag"] = "true", ["at"] = "2026-01-02T03:04:05.0000000+00:00",
            ["binary"] = "text from Go €",
            ["DeadLetterReason"] = "InvalidOrder"
        }, first.Headers);
        Assert.Equal((1, false), (messages[1].DeliveryCount, messages[1].Redelivered));
        Assert.Equal("customer-7", messages[2].Key);
    }

    [Fact]
    public void AValueBodyFromAnotherClientLibraryIsReadable()
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(ValueMessage("text from JMS €"));
        bus.Ready.Enqueue(ValueMessage(new byte[] { 0, 255 }));
        bus.Ready.Enqueue(ValueMessage(42));
        var messages = Receive(bus);
        Assert.Equal("text from JMS €", messages[0].Text);
        Assert.Equal([0, 255], messages[1].Body.ToArray());
        Assert.Equal("42", messages[2].Text);
    }

    [Fact]
    public void SettlementUsesTheReceiverAndTheRestIsReturnedOnClose()
    {
        var bus = new FakeServiceBus();
        foreach (var id in new[] { "one", "two", "three", "four", "five" }) bus.Ready.Enqueue(Message("a", id));
        Receive(bus, messages => new Sequence
        {
            Activities =
            {
                new AcknowledgeMessage { Message = First(messages) },
                new AbandonMessage { Message = new InArgument<BrokerMessage>(context => messages.Get(context)[1]) },
                new DeadLetterMessage { Message = new InArgument<BrokerMessage>(context => messages.Get(context)[2]), Reason = "InvalidOrder" },
                new DeadLetterMessage
                {
                    Message = new InArgument<BrokerMessage>(context => messages.Get(context)[3]),
                    Reason = "InvalidOrder", Description = "No customer"
                }
            }
        });
        Assert.Equal(["complete one", "abandon two", "deadletter three InvalidOrder none", "deadletter four InvalidOrder No customer",
            "abandon five", "receiver.close", "client.dispose"], bus.Calls[2..]);
    }

    [Theory]
    [InlineData(4096, 4096, true)]
    [InlineData(4097, 0, false)]
    [InlineData(1, 4097, false)]
    public void ATooLongReasonFailsBeforeANetworkCall(int reason, int description, bool valid)
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(Message("a"));
        void Run() => Receive(bus, messages => new DeadLetterMessage
        {
            Message = First(messages), Reason = new string('r', reason), Description = new string('d', description)
        });
        if (valid)
        {
            Run();
            Assert.Contains(bus.Calls, call => call.StartsWith("deadletter"));
            return;
        }
        var error = Assert.Throws<BrokerException>(Run);
        Assert.Equal("Service Bus accepts at most 4096 characters in Reason and in Description.", error.Message);
        Assert.DoesNotContain(bus.Calls, call => call.StartsWith("deadletter"));
        Assert.Contains("abandon id-1", bus.Calls);
    }

    [Fact]
    public void PeekContinuesOnOneReceiverAndCannotBeSettled()
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(ServiceBusModelFactory.ServiceBusReceivedMessage(BinaryData.FromString("a"), messageId: "new"));
        bus.Ready.Enqueue(ServiceBusModelFactory.ServiceBusReceivedMessage(BinaryData.FromString("b"), messageId: "seen", deliveryCount: 1));
        var messages = new Variable<BrokerMessage[]>("messages");
        var scope = bus.Scope(new PeekMessages { Source = "orders", MaxMessages = 5 },
            new PeekMessages { Source = "orders", MaxMessages = 5, Messages = messages },
            new Read<BrokerMessage[]>(messages, value => Assert.Equal([("new", 0, false), ("seen", 1, true)],
                value.Select(message => (message.MessageId!, message.DeliveryCount!.Value, message.Redelivered)))),
            new AcknowledgeMessage { Message = First(messages) });
        ((Sequence)scope.Body!.Handler).Variables.Add(messages);
        var error = Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.Contains("was only peeked", error.Message);
        Assert.Equal(["receiver orders None PeekLock prefetch=0", "peek 5 from=", "peek 5 from=", "receiver.close", "client.dispose"],
            bus.Calls);
    }

    [Fact]
    public void LongWorkKeepsTheLockUntilTheMessageIsSettled()
    {
        var bus = new FakeServiceBus();
        bus.Ready.Enqueue(Message("a", locked: TimeSpan.FromSeconds(1)));
        var renewals = 0;
        Receive(bus, messages => new Sequence
        {
            Activities =
            {
                new Delay { Duration = TimeSpan.FromSeconds(3.5) },
                new AcknowledgeMessage { Message = First(messages) },
                new Step(() => renewals = bus.Count("renew id-1")),
                new Delay { Duration = TimeSpan.FromSeconds(1.5) }
            }
        });
        // The fake extends the lock by one second each time. A slow machine renews less often.
        Assert.InRange(renewals, 2, 8);
        Assert.Equal(renewals, bus.Count("renew id-1"));
    }

    [Fact]
    public void RenewalStopsAfterTheProcessingTimeAndCanBeTurnedOff()
    {
        foreach (var (limit, least, most) in new[] { (TimeSpan.Zero, 0, 0), (TimeSpan.FromSeconds(1.5), 1, 3) })
        {
            var bus = new FakeServiceBus();
            // A renewal every half second would make seven.
            bus.Ready.Enqueue(Message("a", locked: TimeSpan.FromSeconds(1)));
            Receive(bus, _ => new Delay { Duration = TimeSpan.FromSeconds(4) }, scope => scope.MaxProcessingTime = limit);
            Assert.InRange(bus.Count("renew id-1"), least, most);
        }
    }

    [Fact]
    public void AMessageWhoseLockIsNearlyOverIsRenewedInTime()
    {
        // The renewal has half of this time. A busy machine can miss that, so there are several attempts.
        var renewed = false;
        for (var i = 0; i < 10 && !renewed; i++)
        {
            var bus = new FakeServiceBus { EndsLocks = true };
            bus.Ready.Enqueue(Message("a", locked: TimeSpan.FromMilliseconds(900)));
            Receive(bus, _ => new Delay { Duration = TimeSpan.FromSeconds(1.2) });
            renewed = bus.Count("renew id-1") > 1;
        }
        Assert.True(renewed);
    }

    [Theory]
    [InlineData(60_000, true, 30_000)]
    [InlineData(60_000, false, 30_000)]
    [InlineData(750, true, 375)]
    [InlineData(750, false, 375)]
    [InlineData(80, true, 40)]
    [InlineData(-5, true, 0)]
    // Failed attempts do not follow each other faster and faster.
    [InlineData(80, false, 100)]
    // The clock of the robot is ahead, so every lock seems to be over.
    [InlineData(-70_000, false, 1_000)]
    public void ARenewalComesBeforeTheLockEndsButNotInATightLoop(int left, bool first, int expected) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expected), ServiceBusDelivery.NextDelay(TimeSpan.FromMilliseconds(left), first));

    [Fact]
    public void AFailedRenewalIsRetriedWhileTheLockLasts()
    {
        var failures = 0;
        var bus = new FakeServiceBus
        {
            On = (call, _) => call == "renew" && ++failures > 0
                ? Task.FromException(new ServiceBusException("synthetic", ServiceBusFailureReason.ServiceBusy)) : Task.CompletedTask
        };
        bus.Ready.Enqueue(Message("a", locked: TimeSpan.FromSeconds(2.5)));
        Receive(bus, messages => new Sequence
        {
            Activities = { new Delay { Duration = TimeSpan.FromSeconds(4.5) }, new AcknowledgeMessage { Message = First(messages) } }
        });
        // The attempts come at half of the remaining time and then with a pause. Settling still decides the outcome.
        Assert.InRange(failures, 2, 8);
        Assert.Contains("complete id-1", bus.Calls);
    }

    [Fact]
    public void ALostLockIsExplainedAndAFailedSettlementCanBeRetried()
    {
        var attempts = 0;
        var bus = new FakeServiceBus
        {
            On = (call, _) => call == "complete" && ++attempts == 1
                ? Task.FromException(new ServiceBusException("synthetic-entity", ServiceBusFailureReason.MessageLockLost)) : Task.CompletedTask
        };
        bus.Ready.Enqueue(Message("a"));
        BrokerException? caught = null;
        var error = new DelegateInArgument<BrokerException>("error");
        Receive(bus, messages => new Sequence
        {
            Activities =
            {
                new TryCatch
                {
                    Try = new AcknowledgeMessage { Message = First(messages) },
                    Catches =
                    {
                        new Catch<BrokerException>
                        {
                            Action = new() { Argument = error, Handler = new Read<BrokerException>(new(error), value => caught = value) }
                        }
                    }
                },
                new AcknowledgeMessage { Message = First(messages) }
            }
        });
        Assert.Equal("MessageLockLost", caught!.Code);
        Assert.StartsWith("The lock on this message has expired. Service Bus will deliver it again.", caught.Message);
        Assert.DoesNotContain("synthetic", caught.ToString());
        Assert.Equal(2, attempts);
    }

    public static TheoryData<Exception, string, string> Failures => new()
    {
        { new ServiceBusException("synthetic", ServiceBusFailureReason.MessagingEntityNotFound), "MessagingEntityNotFound", "Service Bus could not receive messages. Code: MessagingEntityNotFound." },
        { new UnauthorizedAccessException("synthetic"), "Unauthorized", "Service Bus could not receive messages. The shared access policy is wrong or lacks the right to send or listen. Code: Unauthorized." },
        { new InvalidOperationException("synthetic"), "InvalidOperation", "Service Bus could not receive messages. Receiving from a queue or subscription that requires sessions is not supported. Code: InvalidOperation." },
        { new ArgumentException("synthetic"), "InvalidArgument", "Service Bus could not receive messages. A name or value is not allowed. A connection string with EntityPath only works with that queue or topic. Code: InvalidArgument." },
        { new IOException("synthetic"), "IOException", "Service Bus could not receive messages. Code: IOException." }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void ServiceErrorsKeepTheReasonAndDropTheText(Exception failure, string code, string message)
    {
        var bus = new FakeServiceBus { On = (call, _) => call == "receive" ? Task.FromException(failure) : Task.CompletedTask };
        var error = Assert.Throws<BrokerException>(() => Receive(bus));
        Assert.Equal((code, message), (error.Code, error.Message));
        Assert.DoesNotContain("synthetic", error.ToString());
    }

    [Fact]
    public void AFailedReturnStillClosesTheClient()
    {
        var bus = new FakeServiceBus
        {
            On = (call, token) => call switch
            {
                "abandon" => Task.FromException(new ServiceBusException("synthetic", ServiceBusFailureReason.ServiceTimeout)),
                "receiver.close" => Task.Delay(Timeout.Infinite, token),
                _ => Task.CompletedTask
            }
        };
        bus.Ready.Enqueue(Message("a"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Receive(bus);
        Assert.Equal(["abandon id-1", "receiver.close", "client.dispose"], bus.Calls[2..]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task CancelStopsAWaitingReceive()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bus = new FakeServiceBus
        {
            On = (call, token) =>
            {
                if (call != "receive") return Task.CompletedTask;
                started.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            }
        };
        var job = new Job(bus.Scope(new ReceiveMessages { Source = "orders", MaxWait = TimeSpan.FromHours(1) })).Start();
        await started.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        Assert.Equal(ActivityInstanceState.Canceled, await job.Finished);
        Assert.Equal(["receiver.close", "client.dispose"], bus.Calls[2..]);
    }

    [Fact]
    public void TheClientGetsTheTransportAndTimeout()
    {
        var bus = new FakeServiceBus();
        WorkflowInvoker.Invoke(bus.Scope(), Job.Limit);
        Assert.Equal((ServiceBusTransportType.AmqpTcp, TimeSpan.FromSeconds(30)), (bus.Options!.TransportType, bus.Options.RetryOptions.TryTimeout));

        bus = new FakeServiceBus();
        var scope = bus.Scope();
        scope.UseWebSockets = true;
        scope.Timeout = TimeSpan.FromSeconds(7);
        WorkflowInvoker.Invoke(scope, Job.Limit);
        Assert.Equal((ServiceBusTransportType.AmqpWebSockets, TimeSpan.FromSeconds(7)), (bus.Options!.TransportType, bus.Options.RetryOptions.TryTimeout));
        Assert.Equal(["client.dispose"], bus.Calls);

        // The client refuses a longer attempt. The scope itself allows up to a day.
        foreach (var timeout in new[] { TimeSpan.FromMinutes(61), TimeSpan.FromDays(1) })
        {
            bus = new FakeServiceBus();
            scope = bus.Scope();
            scope.Timeout = timeout;
            WorkflowInvoker.Invoke(scope, Job.Limit);
            Assert.Equal(TimeSpan.FromHours(1), bus.Options!.RetryOptions.TryTimeout);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("synthetic")]
    [InlineData("Endpoint=sb://synthetic.example/")]
    [InlineData("Endpoint=sb://synthetic.example/;SharedAccessKeyName=synthetic")]
    [InlineData("SharedAccessKeyName=synthetic;SharedAccessKey=synthetic")]
    public void AnIncompleteConnectionStringFailsWithoutRepeatingIt(string? value)
    {
        var bus = new FakeServiceBus();
        var scope = bus.Scope();
        scope.ConnectionString = value == null ? new InArgument<SecureString>(_ => null!) : Secret(value);
        var error = Assert.ThrowsAny<ArgumentException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
        Assert.Equal("ConnectionString", error.ParamName);
        Assert.DoesNotContain("synthetic", error.ToString());
        Assert.Null(bus.Options);
    }

    [Fact]
    public void TheRealClientAcceptsACompleteConnectionStringWithoutConnecting()
    {
        foreach (var value in new[] { FakeServiceBus.ConnectionString, "Endpoint=sb://synthetic.example/;SharedAccessSignature=SharedAccessSignature sr=x&sig=y&se=1&skn=z" })
        {
            var scope = new FakeServiceBus().Scope();
            scope.ConnectionString = Secret(value);
            scope.CreateClient = null;
            WorkflowInvoker.Invoke(scope, Job.Limit);
        }
    }

    [Fact]
    public void TheProcessingTimeIsLimitedToOneDay()
    {
        foreach (var value in new[] { TimeSpan.FromTicks(-1), TimeSpan.FromDays(1) + TimeSpan.FromTicks(1) })
        {
            var scope = new FakeServiceBus().Scope();
            scope.MaxProcessingTime = value;
            var error = Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(scope, Job.Limit));
            Assert.Equal("MaxProcessingTime", error.ParamName);
        }
    }

    [Fact]
    public Task StudioBindsEverySetting() => Verify<ServiceBusConnectionViewModel>(new ServiceBusConnection(), "Service Bus Connection",
        new("ConnectionString", "Connection string", Input<SecureString>("secret"), Principal: true, Required: true),
        new("UseWebSockets", "Use WebSockets", Input<bool>("web")),
        new("MaxProcessingTime", "Maximum processing time", Input<TimeSpan>("processing")),
        new("Timeout", "Timeout", Input<TimeSpan>("timeout")),
        new("Body", "Body", new ActivityAction(), Principal: true, Required: true));
}
