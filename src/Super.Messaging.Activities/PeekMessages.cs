using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>Reads messages without taking them. The results cannot be settled.</summary>
[DisplayName("Peek Messages")]
[Description("Reads messages without taking or locking them. Available for Azure Service Bus.")]
public sealed class PeekMessages : BrokerActivity
{
    internal const string SourceDescription = "Service Bus queue or topic/Subscriptions/subscription. Add /$DeadLetterQueue to read its dead-letter queue.";
    internal const string MaxMessagesDescription = "Largest number of messages to return, from 1 to 1000. Another peek in the same scope continues after the last one.";
    internal const string MessagesDescription = "Peeked messages. They stay in the queue and cannot be settled.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public PeekMessages() : base("Peek Messages") { }

    /// <summary>The queue or subscription to read.</summary>
    [RequiredArgument, Description(SourceDescription)]
    public InArgument<string> Source { get; set; } = new();

    /// <summary>Largest number of messages to return. Defaults to 10.</summary>
    [Description(MaxMessagesDescription)]
    public InArgument<int> MaxMessages { get; set; } = 10;

    /// <summary>The messages that were read.</summary>
    [Description(MessagesDescription)]
    public OutArgument<BrokerMessage[]> Messages { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live)
    {
        var source = Text(Source.Get(context), nameof(Source));
        var maxMessages = Count(MaxMessages.Get(context), nameof(MaxMessages));
        return token => live.PeekAsync(Title, source, maxMessages, token);
    }

    private protected override void Finish(AsyncCodeActivityContext context, BrokerMessage[] messages) =>
        Messages?.Set(context, messages);
}
