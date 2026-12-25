using System.Activities;
using Super.Messaging.Activities.ViewModels;
using Xunit;
using static Super.Messaging.Activities.Tests.Designer;

namespace Super.Messaging.Activities.Tests;

public sealed class DesignerTests
{
    [Fact]
    public Task PublishBindsTheMessageParts() => Verify<PublishMessageViewModel>(new PublishMessage(), "Publish Message",
        new("Destination", "Destination", Input<string>("topic"), Principal: true, Required: true),
        new("Body", "Body", Input<object>("payload"), Principal: true, Required: true),
        new("Key", "Key", Input<string>("key")),
        new("MessageId", "Message ID", Input<string>("id")),
        new("CorrelationId", "Correlation ID", Input<string>("correlation")),
        new("ContentType", "Content type", Input<string>("type")),
        new("Headers", "Headers", Input<Dictionary<string, string>>("headers")));

    [Fact]
    public Task ReceiveBindsTheLimitsAndResult() => Verify<ReceiveMessagesViewModel>(new ReceiveMessages(), "Receive Messages",
        new("Source", "Source", Input<string>("queue"), Principal: true, Required: true),
        new("MaxMessages", "Maximum messages", Input<int>("limit"), Principal: true),
        new("MaxWait", "Maximum wait", Input<TimeSpan>("wait"), Principal: true),
        new("Messages", "Messages", Output<BrokerMessage[]>("messages"), Principal: true));

    [Fact]
    public Task PeekBindsTheLimitAndResult() => Verify<PeekMessagesViewModel>(new PeekMessages(), "Peek Messages",
        new("Source", "Source", Input<string>("queue"), Principal: true, Required: true),
        new("MaxMessages", "Maximum messages", Input<int>("limit"), Principal: true),
        new("Messages", "Messages", Output<BrokerMessage[]>("messages"), Principal: true));

    [Fact]
    public Task AcknowledgeBindsTheMessage() => Verify<AcknowledgeMessageViewModel>(new AcknowledgeMessage(),
        "Acknowledge Message", new Field("Message", "Message", Input<BrokerMessage>("message"), Principal: true, Required: true));

    [Fact]
    public Task AbandonBindsTheMessage() => Verify<AbandonMessageViewModel>(new AbandonMessage(),
        "Abandon Message", new Field("Message", "Message", Input<BrokerMessage>("message"), Principal: true, Required: true));

    [Fact]
    public Task DeadLetterBindsTheReason() => Verify<DeadLetterMessageViewModel>(new DeadLetterMessage(), "Dead-letter Message",
        new("Message", "Message", Input<BrokerMessage>("message"), Principal: true, Required: true),
        new("Reason", "Reason", Input<string>("reason"), Principal: true, Required: true),
        new("Description", "Description", Input<string>("description")));
}
