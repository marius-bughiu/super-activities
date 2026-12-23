using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities;

/// <summary>Validates JSON locally without a workflow host. No schema or record is fetched from a URI.</summary>
public static class JsonSchemaValidator
{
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
                JToken token => JsonText.FromToken(token),
                JsonElement { ValueKind: JsonValueKind.Undefined } => throw new JsonException(),
                JsonElement element => element.GetRawText(),
                _ when JsonText.IsDictionary(data) => JsonText.FromObject(data),
                _ => throw new ArgumentException("Expected JSON text, a JSON token or a string-keyed dictionary.", nameof(data))
            };
            // Use one strict parser for raw text and converted data. Do not silently
            // discard the first value of a duplicate member before checking it.
            using var document = SchemaEngine.Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or Newtonsoft.Json.JsonException or FormatException or
            NotSupportedException or ObjectDisposedException)
        {
            return [new("", "json", "Expected a JSON document with unique property names and at most 64 levels.")];
        }

        return SchemaEngine.Check(evaluator, json);
    }
}
