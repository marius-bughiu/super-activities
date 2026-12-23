using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

// Converts the accepted input types to JSON text. Schema validation and the token activities share it.
internal static class JsonText
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new TokenWriter() } };

    internal static bool IsDictionary(object data)
    {
        foreach (var type in data.GetType().GetInterfaces())
        {
            if (!type.IsGenericType) continue;
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>))
                return type.GenericTypeArguments[0] == typeof(string);
        }
        return data is IDictionary map && map.Keys.Cast<object>().All(key => key is string);
    }

    internal static string FromObject(object data)
    {
        try { return JsonSerializer.Serialize(data, Options); }
        // A nested JsonElement may be undefined, or a number may be non-finite.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { throw new JsonException(); }
    }

    /// <summary>
    /// Writes a token as JSON text. An ArgumentOutOfRangeException stops a text that gets much longer than the limit.
    /// A FormatException stops a token with too many levels. Its message continues a sentence.
    /// </summary>
    /// <remarks>The builder checks the limit only when it grows.</remarks>
    internal static string FromToken(JToken token, int limit = int.MaxValue)
    {
        // Json.NET normally turns non-finite numbers into JSON strings.
        // Emit the symbols so strict parsing rejects them at any depth.
        using var buffer = new StringWriter(new StringBuilder(0, limit), System.Globalization.CultureInfo.InvariantCulture);
        using var writer = new BoundedWriter(buffer)
        {
            FloatFormatHandling = Newtonsoft.Json.FloatFormatHandling.Symbol
        };
        // Json.NET 13.0.4 added an overload without converters. A host with 13.0.1 to 13.0.3 lacks it.
        token.WriteTo(writer, []);
        writer.Flush();
        return buffer.ToString();
    }

    // Json.NET writes nested tokens recursively. Stop at the limit, long before the stack overflows.
    private sealed class BoundedWriter(TextWriter text) : Newtonsoft.Json.JsonTextWriter(text)
    {
        public override void WriteStartObject()
        {
            Enter();
            base.WriteStartObject();
        }

        public override void WriteStartArray()
        {
            Enter();
            base.WriteStartArray();
        }

        public override void WriteStartConstructor(string name) =>
            throw new FormatException("contains a Constructor token, which is not a JSON value.");

        private void Enter()
        {
            if (Top >= JsonInput.MaxDepth) throw new FormatException($"has more than {JsonInput.MaxDepth} levels.");
        }
    }

    // SpecificContent can include both ordinary CLR values and already-parsed
    // JSON. Preserve a nested JObject or JArray as a JSON value, not its CLR view.
    private sealed class TokenWriter : JsonConverter<JToken>
    {
        public override bool CanConvert(Type typeToConvert) => typeof(JToken).IsAssignableFrom(typeToConvert);

        public override JToken Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, JToken value, JsonSerializerOptions options) =>
            writer.WriteRawValue(FromToken(value));
    }
}
