using System.Text;
using Newtonsoft.Json;

namespace Super.Messaging.Activities;

internal static class MessageBody
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal static (byte[] Body, string ContentType) Write(object? value) => value switch
    {
        null => throw new ArgumentNullException("Body", "Set Body. Use an empty string to send an empty message."),
        string text => (Utf8.GetBytes(text), "text/plain; charset=utf-8"),
        byte[] bytes => ((byte[])bytes.Clone(), "application/octet-stream"),
        // JSON skips every member of a received message, which would silently send "{}".
        BrokerMessage => throw new ArgumentException(
            "Body is a received message. Pass its Text or Body.ToArray() instead.", "Body"),
        _ => (WriteJson(value), "application/json")
    };

    private static byte[] WriteJson(object value)
    {
        try
        {
            using var text = new StringWriter();
            // Ignore JsonConvert.DefaultSettings, which another package in the process may have changed.
            JsonSerializer.Create().Serialize(text, value);
            return Utf8.GetBytes(text.ToString());
        }
        catch (Exception)
        {
            // Getter and serializer errors can quote the value.
            throw new ArgumentException($"Cannot write a value of type {value.GetType().Name} as JSON.", "Body");
        }
    }
}
