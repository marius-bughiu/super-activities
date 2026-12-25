using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>
/// Takes up to a number of messages and leaves them unsettled. Any message that is not acknowledged
/// before the connection scope ends is delivered again.
/// </summary>
[DisplayName("Receive Messages")]
[Description("Receives up to a number of messages within a maximum wait. Unacknowledged messages are delivered again.")]
public sealed class ReceiveMessages : BrokerActivity
{
    internal const string SourceDescription = "Kafka topic, RabbitMQ queue, Service Bus queue or topic/Subscriptions/subscription.";
    internal const string MaxMessagesDescription = "Largest number of messages to return, from 1 to 1000. Take only as many as the job can finish in time.";
    internal const string MaxWaitDescription = "Longest wait for a first message. Returns sooner when messages are available and an empty array when none arrive.";
    internal const string MessagesDescription = "Received messages in delivery order. Settle each one inside the same connection scope.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public ReceiveMessages() : base("Receive Messages") { }

    /// <summary>The queue, topic or subscription to read.</summary>
    [RequiredArgument, Description(SourceDescription)]
    public InArgument<string> Source { get; set; } = new();

    /// <summary>Largest number of messages to return. Defaults to 10.</summary>
    [Description(MaxMessagesDescription)]
    public InArgument<int> MaxMessages { get; set; } = 10;

    /// <summary>Longest wait for a first message. Defaults to 30 seconds.</summary>
    [Description(MaxWaitDescription)]
    public InArgument<TimeSpan> MaxWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The received messages. Empty when none arrived in time.</summary>
    [Description(MessagesDescription)]
    public OutArgument<BrokerMessage[]> Messages { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live)
    {
        var source = Text(Source.Get(context), nameof(Source));
        var maxMessages = Count(MaxMessages.Get(context), nameof(MaxMessages));
        var maxWait = Duration(MaxWait.Get(context), nameof(MaxWait));
        return token => live.ReceiveAsync(Title, source, maxMessages, maxWait, token);
    }

    private protected override void Finish(AsyncCodeActivityContext context, BrokerMessage[] messages) =>
        Messages?.Set(context, messages);
}
