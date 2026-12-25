using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>Moves a received message to the dead-letter destination and records the reason.</summary>
[DisplayName("Dead-letter Message")]
[Description("Moves a received message aside for investigation and records the reason with it.")]
public sealed class DeadLetterMessage : BrokerActivity
{
    internal const string MessageDescription = "Message from Receive Messages in the same connection scope.";
    internal const string ReasonDescription = "Short, stable reason such as InvalidOrder. It is stored with the message, so leave out sensitive values.";
    internal const string DescriptionDescription = "Optional detail for the person who investigates. It is stored with the message, so leave out sensitive values.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public DeadLetterMessage() : base("Dead-letter Message") { }

    /// <summary>The received message.</summary>
    [RequiredArgument, Description(MessageDescription)]
    public InArgument<BrokerMessage> Message { get; set; } = new();

    /// <summary>Why the message cannot be processed.</summary>
    [RequiredArgument, Description(ReasonDescription)]
    public InArgument<string> Reason { get; set; } = new();

    /// <summary>Optional detail about the failure.</summary>
    [Description(DescriptionDescription)]
    public InArgument<string> Description { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live)
    {
        var reason = Text(Reason.Get(context), nameof(Reason));
        var description = Description?.Get(context);
        return Settle(live, BrokerCapabilities.DeadLetter, Message.Get(context), (session, delivery, token) =>
            session.DeadLetterAsync(delivery, reason, string.IsNullOrEmpty(description) ? null : description, token));
    }
}
