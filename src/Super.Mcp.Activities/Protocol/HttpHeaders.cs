using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Mcp.Activities;

/// <summary>An argument of a tool that Streamable HTTP repeats in the header <c>Mcp-Param-{Name}</c>.</summary>
internal sealed record MirroredArgument(string Name, IReadOnlyList<string> Path);

/// <summary>The rules of Streamable HTTP for headers.</summary>
internal static class HttpHeaders
{
    private const string Keyword = "x-mcp-header", Start = "=?base64?", End = "?=";
    private const long SafeInteger = (1L << 53) - 1;

    // Set by this client, by HttpClient or by the connection.
    private static readonly string[] Reserved = ["accept", "connection", "host", "keep-alive", "te", "trailer", "transfer-encoding", "upgrade"];

    /// <summary>Whether a header of the project is well formed and does not change the protocol itself.</summary>
    internal static bool Check(string? name, string? value) =>
        IsToken(name) && value is { Length: <= 16384 } && value.All(c => c is >= ' ' and <= '~') &&
        !Reserved.Contains(name!.ToLowerInvariant()) &&
        !name.StartsWith("mcp-", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("content-", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase);

    /// <summary>A value as it is, or as Base64 if a header cannot carry it.</summary>
    internal static string Encode(string value) =>
        value.Length > 0 && value.All(c => c is >= ' ' and <= '~') && value[0] != ' ' && value[^1] != ' ' &&
        !(value.StartsWith(Start, StringComparison.Ordinal) && value.EndsWith(End, StringComparison.Ordinal))
            ? value : Start + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + End;

    /// <summary>
    /// The arguments that a tool wants in headers. Null if it asks for them in a way that the specification does not
    /// allow, because a client must not offer such a tool.
    /// </summary>
    internal static IReadOnlyList<MirroredArgument>? Read(JsonElement tool)
    {
        if (!tool.TryGetProperty("inputSchema", out var schema)) return [];
        var found = new List<MirroredArgument>();
        return Walk(schema, [], reachable: true, found) &&
            found.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == found.Count ? found : null;
    }

    // The keyword counts only on a property that is always at the same place, below nothing but "properties".
    private static bool Walk(JsonElement schema, string[] path, bool reachable, List<MirroredArgument> found)
    {
        if (schema.ValueKind == JsonValueKind.Array)
            return schema.EnumerateArray().All(item => Walk(item, path, reachable: false, found));
        if (schema.ValueKind != JsonValueKind.Object) return true;
        foreach (var part in schema.EnumerateObject())
        {
            switch (part.Name)
            {
                case Keyword:
                    if (!reachable || path.Length == 0 || part.Value.ValueKind != JsonValueKind.String ||
                        !IsToken(part.Value.GetString()) || !IsPrimitive(schema)) return false;
                    found.Add(new(part.Value.GetString()!, path));
                    break;
                case "properties" when part.Value.ValueKind == JsonValueKind.Object:
                    if (!part.Value.EnumerateObject().All(item => Walk(item.Value, [.. path, item.Name], reachable, found))) return false;
                    break;
                // Data, not schemas.
                case "const" or "default" or "enum" or "examples": break;
                default:
                    if (!Walk(part.Value, path, reachable: false, found)) return false;
                    break;
            }
        }
        return true;
    }

    // Servers built with the C# SDK describe an optional parameter as ["string","null"].
    private static bool IsPrimitive(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Array) return IsPrimitive(schema.Text("type"));
        var names = type.EnumerateArray().Where(name => name.ValueKind != JsonValueKind.String || !name.ValueEquals("null")).ToList();
        return names.Count > 0 && names.All(name => name.ValueKind == JsonValueKind.String && IsPrimitive(name.GetString()));
    }

    private static bool IsPrimitive(string? type) => type is "string" or "integer" or "boolean";

    /// <summary>The headers for a call. An argument that is missing or null has none.</summary>
    internal static IReadOnlyList<KeyValuePair<string, string>> Values(IReadOnlyList<MirroredArgument> mirrored, JsonObject arguments)
    {
        var result = new List<KeyValuePair<string, string>>();
        foreach (var item in mirrored)
        {
            JsonNode? value = arguments;
            foreach (var step in item.Path) value = (value as JsonObject)?[step];
            if (value is not JsonValue) continue;
            var element = JsonSerializer.SerializeToElement(value);
            string? text = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                // A Decimal of the workflow can be 5.0, which is a whole number in JSON Schema too.
                JsonValueKind.Number when IsWhole(element.GetRawText()) && element.TryGetDecimal(out decimal number) && number is >= -SafeInteger and <= SafeInteger =>
                    ((long)number).ToString(CultureInfo.InvariantCulture),
                _ => throw new McpException("An argument that the tool wants in a header is not a text, a whole number or a Boolean.")
            };
            result.Add(new(item.Name, text!));
        }
        return result;
    }

    // The text decides, because a Decimal rounds 1e-29 to zero. The header would then differ from the body.
    private static bool IsWhole(string number)
    {
        var parts = number.Split('e', 'E');
        string whole = parts[0].Split('.')[0];
        // The digits without the zeros at the end. The number is whole if the point is not in front of one of them.
        string digits = parts[0].Replace(".", "", StringComparison.Ordinal).TrimEnd('0');
        if (digits.TrimStart('-', '0').Length == 0) return true;
        int exponent = 0;
        return (parts.Length == 1 || int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)) &&
            (long)whole.Length + exponent >= digits.Length;
    }

    // RFC 9110, section 5.6.2
    private static bool IsToken(string? text) => text is { Length: > 0 and <= 128 } &&
        text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' || "!#$%&'*+-.^_`|~".Contains(c));
}
