using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>Tells the broker that a received message is done.</summary>
[DisplayName("Acknowledge Message")]
[Description("Marks a received message as done so that the broker does not deliver it again.")]
public sealed class AcknowledgeMessage : BrokerActivity
{
    internal const string MessageDescription = "Message from Receive Messages in the same connection scope. Acknowledge it after its work has succeeded.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public AcknowledgeMessage() : base("Acknowledge Message") { }

    /// <summary>The received message.</summary>
    [RequiredArgument, Description(MessageDescription)]
    public InArgument<BrokerMessage> Message { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live) => Settle(live, BrokerCapabilities.Acknowledge, Message.Get(context),
            (session, delivery, token) => session.AcknowledgeAsync(delivery, token));
}
