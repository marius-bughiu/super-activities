using System.Runtime.Serialization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using HiddenFromSystemTextJson = System.Text.Json.Serialization.JsonIgnoreAttribute;

namespace Super.Messaging.Activities;

/// <summary>
/// One message in broker-neutral form. JSON serializers skip every member and ToString returns the
/// type name, so logging the object does not write the payload. It holds no link to the broker and
/// can be kept after the connection closes, but it can no longer be settled then.
/// </summary>
[DataContract]
public sealed class BrokerMessage
{
    // Newtonsoft also serializes private data members unless they are ignored.
    [DataMember, JsonIgnore]
    private readonly byte[] _body;

    /// <summary>Creates a message around a body that the caller does not change afterwards.</summary>
    public BrokerMessage(byte[] body) => _body = body ?? throw new ArgumentNullException(nameof(body));

    /// <summary>The payload as sent. Use <c>Body.ToArray()</c> for a byte array.</summary>
    [JsonIgnore, HiddenFromSystemTextJson]
    public ReadOnlyMemory<byte> Body => _body;

    /// <summary>The payload decoded as UTF-8.</summary>
    [JsonIgnore, HiddenFromSystemTextJson]
    public string Text => Encoding.UTF8.GetString(_body);

    /// <summary>Text headers. A header the provider cannot represent as text is left out.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public Dictionary<string, string> Headers { get; init; } = new();

    /// <summary>The queue, topic or subscription that delivered the message. Null on a new message.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public string? Source { get; init; }

    /// <summary>Identifies the message for duplicate checks. Null if the publisher set none.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public string? MessageId { get; init; }

    /// <summary>Links the message to a request or business transaction.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public string? CorrelationId { get; init; }

    /// <summary>The Kafka key, the Service Bus session ID or partition key, or the RabbitMQ routing key.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public string? Key { get; init; }

    /// <summary>The media type of the body, such as <c>application/json</c>.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public string? ContentType { get; init; }

    /// <summary>How often the broker has delivered this message, including this time. Null if it does not count.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public int? DeliveryCount { get; init; }

    /// <summary>Whether the broker marks this as a repeated delivery. False does not rule one out.</summary>
    [DataMember, JsonIgnore, HiddenFromSystemTextJson]
    public bool Redelivered { get; init; }

    /// <summary>Parses the body as JSON and keeps date strings as text.</summary>
    /// <exception cref="FormatException">The body is not valid JSON.</exception>
    public JToken ReadJson()
    {
        try
        {
            using var reader = new JsonTextReader(new StringReader(Text)) { DateParseHandling = DateParseHandling.None };
            var token = JToken.ReadFrom(reader);
            if (!reader.Read()) return token;
        }
        catch (JsonException)
        {
            // Reader errors quote property names and characters from the payload.
        }
        throw new FormatException("The message body is not valid JSON.");
    }
}
