using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>Returns a received message to the queue for another attempt.</summary>
[DisplayName("Abandon Message")]
[Description("Returns a received message to the queue for another delivery. Available for RabbitMQ and Azure Service Bus.")]
public sealed class AbandonMessage : BrokerActivity
{
    internal const string MessageDescription = "Message from Receive Messages in the same connection scope. It can be delivered again at once.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public AbandonMessage() : base("Abandon Message") { }

    /// <summary>The received message.</summary>
    [RequiredArgument, Description(MessageDescription)]
    public InArgument<BrokerMessage> Message { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live) => Settle(live, BrokerCapabilities.Abandon, Message.Get(context),
            (session, delivery, token) => session.AbandonAsync(delivery, token));
}
