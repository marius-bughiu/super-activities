using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Validates JSON locally without a workflow host. No schema or record is fetched from a URI.</summary>
public static class JsonSchemaValidator
{
    private static readonly JsonSerializerOptions DictionaryOptions = new() { Converters = { new TokenWriter() } };

    /// <summary>
    /// Checks one document against a trusted schema. Omit $schema for draft-07.
    /// A valid document returns an empty array. An unreadable document reports a root error.
    /// </summary>
    /// <param name="data">JSON text, a JToken, a JsonElement or a string-keyed dictionary.</param>
    /// <param name="schema">Schema text in draft 4, 6, 7, 2019-09 or 2020-12.</param>
    /// <exception cref="ArgumentException">The schema is invalid or the data type is unsupported.</exception>
    public static JsonValidationError[] Validate(object data, string schema)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(schema);
        using var evaluator = SchemaEngine.Compile(schema);

        string json;
        try
        {
            json = data switch
            {
                string text => text,
                JToken token => SerializeToken(token),
                JsonElement { ValueKind: JsonValueKind.Undefined } => throw new JsonException(),
                JsonElement element => element.GetRawText(),
                _ when IsDictionary(data) => SerializeDictionary(data),
                _ => throw new ArgumentException("Expected JSON text, a JSON token or a string-keyed dictionary.", nameof(data))
            };
            // Use one strict parser for raw text and converted data. Do not silently
            // discard the first value of a duplicate member before checking it.
            using var document = SchemaEngine.Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or Newtonsoft.Json.JsonException or
            NotSupportedException or ObjectDisposedException)
        {
            return [new("", "json", "Expected a JSON document with unique property names and at most 64 levels.")];
        }

        return SchemaEngine.Check(evaluator, json);
    }

    private static bool IsDictionary(object data)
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

    private static string SerializeDictionary(object data)
    {
        try { return JsonSerializer.Serialize(data, DictionaryOptions); }
        // A nested JsonElement may be undefined, or a number may be non-finite.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { throw new JsonException(); }
    }

    private static string SerializeToken(JToken token)
    {
        // Json.NET normally turns non-finite numbers into JSON strings.
        // Emit the symbols so strict parsing rejects them at any depth.
        using var buffer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using var writer = new Newtonsoft.Json.JsonTextWriter(buffer)
        {
            FloatFormatHandling = Newtonsoft.Json.FloatFormatHandling.Symbol
        };
        token.WriteTo(writer);
        writer.Flush();
        return buffer.ToString();
    }

    // SpecificContent can include both ordinary CLR values and already-parsed
    // JSON. Preserve a nested JObject or JArray as a JSON value, not its CLR view.
    private sealed class TokenWriter : JsonConverter<JToken>
    {
        public override bool CanConvert(Type typeToConvert) => typeof(JToken).IsAssignableFrom(typeToConvert);

        public override JToken Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, JToken value, JsonSerializerOptions options) =>
            writer.WriteRawValue(SerializeToken(value));
    }
}
