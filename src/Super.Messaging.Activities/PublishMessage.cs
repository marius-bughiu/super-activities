using System.Activities;
using System.ComponentModel;

namespace Super.Messaging.Activities;

/// <summary>Sends one message and completes when the broker confirms it.</summary>
[DisplayName("Publish Message")]
[Description("Sends a message through the enclosing broker connection and waits for confirmation.")]
public sealed class PublishMessage : BrokerActivity
{
    internal const string DestinationDescription = "Kafka topic, Service Bus queue or topic, or RabbitMQ routing key. With RabbitMQ's default exchange the routing key is the queue name.";
    internal const string BodyDescription = "String and byte array values are sent as they are. Any other value is sent as JSON.";
    internal const string KeyDescription = "Kafka message key or Service Bus session ID. Messages with the same key go to the same partition. Not available for RabbitMQ.";
    internal const string MessageIdDescription = "Identifies the message so that receivers can detect duplicates. Empty creates a new GUID.";
    internal const string CorrelationIdDescription = "Links the message to a request or business transaction.";
    internal const string ContentTypeDescription = "Media type of the body. Empty chooses text/plain, application/octet-stream or application/json from the Body type.";
    internal const string HeadersDescription = "Additional text headers. The current trace context is added unless you set traceparent here.";

    /// <summary>Creates the activity with a display name that UiPath treats as private.</summary>
    public PublishMessage() : base("Publish Message") { }

    /// <summary>The topic, queue or routing key.</summary>
    [RequiredArgument, Description(DestinationDescription)]
    public InArgument<string> Destination { get; set; } = new();

    /// <summary>The payload as text, bytes or an object to serialize as JSON.</summary>
    [RequiredArgument, Description(BodyDescription)]
    public InArgument<object> Body { get; set; } = new();

    /// <summary>Optional Kafka key or Service Bus session ID.</summary>
    [Description(KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>Optional message ID. Empty creates a GUID.</summary>
    [Description(MessageIdDescription)]
    public InArgument<string> MessageId { get; set; } = new();

    /// <summary>Optional correlation ID.</summary>
    [Description(CorrelationIdDescription)]
    public InArgument<string> CorrelationId { get; set; } = new();

    /// <summary>Optional media type that replaces the one chosen from the body.</summary>
    [Description(ContentTypeDescription)]
    public InArgument<string> ContentType { get; set; } = new();

    /// <summary>Optional text headers.</summary>
    [Description(HeadersDescription)]
    public InArgument<Dictionary<string, string>> Headers { get; set; } = new();

    private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
        LiveConnection live)
    {
        var destination = Text(Destination.Get(context), nameof(Destination));
        var (body, contentType) = MessageBody.Write(Body.Get(context));
        var message = new BrokerMessage(body)
        {
            Key = Optional(Key?.Get(context)),
            MessageId = Optional(MessageId?.Get(context)) ?? Guid.NewGuid().ToString(),
            CorrelationId = Optional(CorrelationId?.Get(context)),
            ContentType = Optional(ContentType?.Get(context)) ?? contentType,
            Headers = TraceHeaders.AddCurrent(new(Headers?.Get(context) ?? new()))
        };
        return token => live.PublishAsync(Title, destination, message, token);
    }

    private static string? Optional(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
