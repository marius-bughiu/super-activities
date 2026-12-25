using System.Collections;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Mcp.Activities;

/// <summary>Turns the inputs of an activity into JSON.</summary>
internal static class McpArguments
{
    private const int Depth = 32;
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static JsonObject Read(string activity, string? json, IDictionary<string, object>? values)
    {
        if (!string.IsNullOrWhiteSpace(json) && values != null)
            throw new McpException($"'{activity}' takes arguments as JSON or as a dictionary, not both.");
        if (values != null)
        {
            try { return FromDictionary(activity, values, 0); }
            // A JSON value of the workflow can be nested too deeply or belong to a document that is closed.
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
            throw new McpException($"The arguments of '{activity}' contain a value that is no valid JSON.");
        }
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = Depth }) is JsonObject body && Settle(body)) return body;
        }
        // The message of the parser can repeat a part of the text.
        catch (Exception error) when (error is JsonException or ArgumentException) { }
        throw new McpException($"The JSON arguments of '{activity}' are not one JSON object with unique names.");
    }

    /// <summary>Compact JSON for the hash of an audit record. It keeps letters such as "ü" as they are.</summary>
    internal static string Text(JsonObject body) => body.ToJsonString(Plain);

    // The nodes find a duplicate name only when somebody reads the object.
    private static bool Settle(JsonNode? node) => node switch
    {
        JsonObject body => body.All(item => Settle(item.Value)),
        JsonArray list => list.All(Settle),
        _ => true
    };

    private static JsonObject FromDictionary(string activity, IEnumerable<KeyValuePair<string, object>> values, int depth)
    {
        var result = new JsonObject();
        foreach (var (name, value) in values) result[name] = Convert(activity, name, value, depth + 1);
        return result;
    }

    private static JsonNode? Convert(string activity, string name, object? value, int depth)
    {
        if (depth > Depth) throw new McpException($"The argument '{name}' of '{activity}' is nested too deeply.");
        switch (value)
        {
            case null or DBNull: return null;
            case string text: return JsonValue.Create(text);
            case bool flag: return JsonValue.Create(flag);
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                return JsonNode.Parse(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
            case double or float when double.IsFinite(System.Convert.ToDouble(value, CultureInfo.InvariantCulture)):
                return JsonNode.Parse(((IFormattable)value).ToString("R", CultureInfo.InvariantCulture));
            case DateTime or DateTimeOffset: return JsonValue.Create(((IFormattable)value).ToString("O", CultureInfo.InvariantCulture));
            case Guid or Uri: return JsonValue.Create(value.ToString());
            case JsonElement element: return JsonNode.Parse(element.GetRawText());
            case JsonNode node: return node.DeepClone();
            case IDictionary<string, object> map: return FromDictionary(activity, map, depth);
        }
        // UiPath's own activities produce these. Their text is JSON. A reference to the library would tie this package to its version.
        if (value.GetType().FullName is "Newtonsoft.Json.Linq.JObject" or "Newtonsoft.Json.Linq.JArray")
            return JsonNode.Parse(value.ToString()!, documentOptions: new JsonDocumentOptions { MaxDepth = Depth });
        if (value is IDictionary { Keys: var keys } other && keys.Cast<object>().All(key => key is string))
            return FromDictionary(activity, keys.Cast<string>().Select(key => KeyValuePair.Create(key, other[key]!)), depth);
        if (value is IEnumerable and not IDictionary && value.GetType().Namespace?.StartsWith("Newtonsoft", StringComparison.Ordinal) != true)
            return new JsonArray(((IEnumerable)value).Cast<object?>().Select(item => Convert(activity, name, item, depth + 1)).ToArray());
        throw new McpException($"The argument '{name}' of '{activity}' has the type {value.GetType().Name}. Use a text, a number, a Boolean, " +
            "a date, a list or a dictionary of them, or pass JSON.");
    }
}
