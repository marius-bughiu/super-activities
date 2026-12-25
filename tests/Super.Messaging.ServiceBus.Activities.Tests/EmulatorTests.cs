using System.Activities;
using System.Activities.Statements;
using System.Net;
using Super.Messaging.Activities;
using Super.Messaging.Activities.Tests;
using Super.OpenTelemetry.Activities.Tests;
using Xunit;

namespace Super.Messaging.ServiceBus.Activities.Tests;

/// <summary>Runs against the emulator and the queues of tools/integration/service-bus. Each test leaves its queue empty.</summary>
public sealed class EmulatorTests
{
    private const string Emulator = "SUPER_SERVICE_BUS_EMULATOR";

    // The emulator accepts only this documented key. It is not a secret.
    private static readonly string ConnectionString =
        $"Endpoint=sb://{Environment.GetEnvironmentVariable(Emulator)};SharedAccessKeyName=RootManageSharedAccessKey;" +
        "SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    private static void Run(params Activity[] steps)
    {
        var body = new Sequence();
        foreach (var step in steps) body.Activities.Add(step);
        var secret = new NetworkCredential("", ConnectionString).SecurePassword;
        WorkflowInvoker.Invoke(new ServiceBusConnection
        {
            ConnectionString = new InArgument<System.Security.SecureString>(_ => secret), Body = new() { Handler = body }
        }, Job.Limit);
    }

    private static PublishMessage Publish(string queue, string body) => new()
    {
        Destination = queue, Body = new InArgument<object>(_ => body), MessageId = "id-" + body
    };

    private static Sequence Receive(string source, Action<BrokerMessage[]> check,
        params Func<Func<int, InArgument<BrokerMessage>>, Activity>[] then)
    {
        var messages = new Variable<BrokerMessage[]>("messages");
        var steps = new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new ReceiveMessages { Source = source, MaxMessages = 2, MaxWait = TimeSpan.FromSeconds(10), Messages = messages },
                new Read<BrokerMessage[]>(messages, check)
            }
        };
        foreach (var step in then) steps.Activities.Add(step(index => new(context => messages.Get(context)[index])));
        return steps;
    }

    [IntegrationFact(Emulator)]
    public void ALockOutlivesItsDurationAndUnsettledMessagesComeBack()
    {
        Run(Publish("long-work", "a"));
        Run(Receive("long-work", messages => Assert.Equal((1, false), (Assert.Single(messages).DeliveryCount, messages[0].Redelivered))));
        Run(Receive("long-work", messages => Assert.Equal((2, true), (Assert.Single(messages).DeliveryCount, messages[0].Redelivered)),
            message => new AbandonMessage { Message = message(0) }));
        // The lock of this queue lasts five seconds.
        Run(Receive("long-work", messages => Assert.Equal(3, Assert.Single(messages).DeliveryCount),
            _ => new Delay { Duration = TimeSpan.FromSeconds(12) }, message => new AcknowledgeMessage { Message = message(0) }));
        Run(Receive("long-work", Assert.Empty));
    }

    [IntegrationFact(Emulator)]
    public void ARejectedMessageKeepsItsReasonAndAPeekLocksNothing()
    {
        Run(Publish("rejected", "a"), new PeekMessages { Source = "rejected" },
            Receive("rejected", messages => Assert.Single(messages), message => new DeadLetterMessage
            {
                Message = message(0), Reason = "InvalidOrder", Description = "No customer"
            }));
        Run(Receive("rejected/$DeadLetterQueue", messages =>
        {
            var message = Assert.Single(messages);
            Assert.Equal(("a", "id-a"), (message.Text, message.MessageId));
            Assert.Equal("InvalidOrder", message.Headers["DeadLetterReason"]);
            Assert.Equal("No customer", message.Headers["DeadLetterErrorDescription"]);
        }, message => new AcknowledgeMessage { Message = message(0) }));
    }
}
