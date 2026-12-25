using System.Text;
using Confluent.Kafka;
using Super.Messaging.Activities;

namespace Super.Messaging.Kafka.Activities;

/// <summary>A received message with its place in the partition ledger.</summary>
internal sealed class KafkaDelivery : BrokerDelivery
{
    internal KafkaDelivery(KafkaConsumer consumer, OffsetLedger partition, ConsumeResult<byte[], byte[]> original)
        : base(KafkaMessages.Read(original)) =>
        (Consumer, Partition, Original, Entry) = (consumer, partition, original, partition.Add(original));

    internal KafkaConsumer Consumer { get; }
    internal OffsetLedger Partition { get; }
    internal OffsetLedger.Entry Entry { get; }
    internal ConsumeResult<byte[], byte[]> Original { get; }

    /// <summary>The dead-letter copy is stored. A retry after a failed commit must not send another.</summary>
    internal bool Copied { get; set; }
}

/// <summary>Maps the neutral message to Kafka, which only has a key, a value and headers.</summary>
internal static class KafkaMessages
{
    private const string MessageId = "message-id";
    private const string CorrelationId = "correlation-id";
    private const string ContentType = "content-type";

    internal static Message<byte[], byte[]> Write(BrokerMessage message)
    {
        var headers = new Headers();
        foreach (var (name, value) in message.Headers) headers.Add(name, Encoding.UTF8.GetBytes(value ?? ""));
        Set(headers, MessageId, message.MessageId);
        Set(headers, CorrelationId, message.CorrelationId);
        Set(headers, ContentType, message.ContentType);
        return new()
        {
            Key = message.Key == null ? null! : Encoding.UTF8.GetBytes(message.Key),
            Value = message.Body.ToArray(),
            Headers = headers
        };
    }

    internal static BrokerMessage Read(ConsumeResult<byte[], byte[]> result)
    {
        // Kafka allows a header more than once. The last value wins, as in the client's own lookup.
        var headers = new Dictionary<string, string>();
        foreach (var header in result.Message.Headers ?? new Headers()) headers[header.Key] = Text(header.GetValueBytes()) ?? "";
        return new(result.Message.Value ?? Array.Empty<byte>())
        {
            Source = result.Topic,
            // The position is unique in the topic and stays the same when the message is delivered again.
            MessageId = headers.GetValueOrDefault(MessageId) ?? Position(result),
            CorrelationId = headers.GetValueOrDefault(CorrelationId),
            ContentType = headers.GetValueOrDefault(ContentType),
            Key = Text(result.Message.Key),
            Headers = headers
        };
    }

    /// <summary>Copies the raw key, value and headers and adds the reason.</summary>
    internal static Message<byte[], byte[]> DeadLetter(ConsumeResult<byte[], byte[]> original, string reason, string? description)
    {
        var headers = new Headers();
        foreach (var header in original.Message.Headers ?? new Headers()) headers.Add(header);
        Set(headers, DeadLetterHeaders.Reason, reason);
        headers.Remove(DeadLetterHeaders.Description);
        Set(headers, DeadLetterHeaders.Description, description);
        Set(headers, DeadLetterHeaders.Source, Position(original));
        return new() { Key = original.Message.Key, Value = original.Message.Value, Headers = headers };
    }

    private static string Position(ConsumeResult<byte[], byte[]> result) =>
        $"{result.Topic}/{result.Partition.Value}/{result.Offset.Value}";

    private static string? Text(byte[]? value) => value == null ? null : Encoding.UTF8.GetString(value);

    private static void Set(Headers headers, string name, string? value)
    {
        if (value == null) return;
        headers.Remove(name);
        headers.Add(name, Encoding.UTF8.GetBytes(value));
    }
}
