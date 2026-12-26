using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using JsonElement = System.Text.Json.JsonElement;
using JsonException = System.Text.Json.JsonException;

namespace Super.Json.Activities;

// Reads activity inputs into tokens. Messages name a position but never quote the document,
// because activity errors reach the Robot and Orchestrator logs.
internal static class JsonInput
{
    internal const int MaxDepth = 64;

    /// <summary>Reads a document. A string is JSON text. A token is checked and returned as is, so clone it before an edit.</summary>
    internal static JToken Read(object? data, string name, bool keepDigits = false)
    {
        if (data is null) throw new ArgumentNullException(name, $"{name} has no value. Use the text null for a JSON null.");
        if (data is not (string or JToken or JsonElement) && !JsonText.IsDictionary(data))
            throw new ArgumentException($"{name} must be JSON text, a JSON token or a string-keyed dictionary.", name);
        return Convert(data, name, keepDigits);
    }

    /// <summary>Converts a workflow value to a new token. A string becomes a JSON string.</summary>
    internal static JToken FromValue(object? value, string name) => value switch
    {
        null => JValue.CreateNull(),
        string text => new JValue(text),
        // JSON text would turn a decimal into a double.
        decimal number => new JValue(number),
        JToken token => Convert(token, name).DeepClone(),
        _ => Convert(value, name)
    };

    private static JToken Convert(object data, string name, bool keepDigits = false)
    {
        try
        {
            if (data is JToken token)
            {
                Measure(token);
                return token;
            }
            return Parse(data switch
            {
                string text => text,
                JsonElement { ValueKind: System.Text.Json.JsonValueKind.Undefined } => throw new JsonException(),
                JsonElement element => element.GetRawText(),
                _ => JsonText.FromObject(data)
            }, keepDigits);
        }
        catch (FormatException error) { throw new ArgumentException($"{name} {error.Message}", name); }
        catch (Exception error) when (error is JsonException or NotSupportedException or ObjectDisposedException)
        {
            throw new ArgumentException($"{name} of type {data.GetType()} cannot be converted to JSON.", name);
        }
    }

    /// <summary>Parses strict JSON text. Dates stay text. The message of a FormatException continues a sentence.</summary>
    internal static JToken Parse(string text, bool keepDigits = false)
    {
        try
        {
            // Json.NET accepts comments, single quotes and duplicate names. Check the text with the strict parser first.
            using (SchemaEngine.Parse(text)) { }
        }
        catch (JsonException error)
        {
            var position = error.LineNumber is { } line
                ? string.Create(CultureInfo.InvariantCulture, $" Check line {line + 1}, byte {error.BytePositionInLine + 1}.") : "";
            throw new FormatException($"must be one JSON document with unique property names and at most {MaxDepth} levels.{position}");
        }

        JToken token;
        try
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            token = JToken.ReadFrom(reader);
        }
        // Json.NET limits an integer to 380 digits.
        catch (JsonReaderException) { throw new FormatException("contains a number that is too long."); }
        Measure(token);
        if (keepDigits)
        {
            using var document = SchemaEngine.Parse(text);
            KeepDigits(token, document.RootElement);
        }
        return token;
    }

    // Json.NET reads 9007199254740993.0 as a Double, which ends in 2. That is another ID.
    private static void KeepDigits(JToken token, JsonElement source)
    {
        if (token is JObject map)
        {
            foreach (var member in source.EnumerateObject()) KeepDigits(map.Property(member.Name)!.Value, member.Value);
        }
        else if (token is JArray list)
        {
            foreach (var (item, element) in list.Zip(source.EnumerateArray())) KeepDigits(item, element);
        }
        // A decimal must be the closer one of the two. It rounds a very small number more than a Double does.
        else if (token is JValue { Value: double number } value && source.TryGetDecimal(out var exact) &&
            double.Parse(exact.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) == number)
        {
            // .NET writes the Double 1E+28 like this, although its exact value is another one. Text with all its digits means them.
            bool same = source.GetRawText().AsSpan().IndexOfAny('E', 'e') < 0 ? JsonScalar.AreEqual(new JValue(exact), value)
                : JsonScalar.CompareNotation(new JValue(exact), value) == 0;
            if (!same) value.Value = exact;
        }
    }

    /// <summary>Counts the values of a tree without recursion and rejects what JSON text cannot represent.</summary>
    internal static (int Values, int Depth) Measure(JToken root)
    {
        int values = 0, deepest = 0;
        var pending = new Stack<(JToken Token, int Depth)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var item))
        {
            var (token, depth) = item;
            values++;
            if (token is JContainer container and (JObject or JArray))
            {
                if (++depth > MaxDepth) throw new FormatException($"has more than {MaxDepth} levels.");
                deepest = Math.Max(deepest, depth);
                foreach (var child in container.Children())
                    pending.Push((child is JProperty property ? property.Value : child, depth));
            }
            else if (token is JRaw || token.Type is not (JTokenType.Integer or JTokenType.Float or JTokenType.String or
                JTokenType.Boolean or JTokenType.Null or JTokenType.Date or JTokenType.Bytes or JTokenType.Guid or
                JTokenType.Uri or JTokenType.TimeSpan))
                throw new FormatException($"contains a {token.Type} token, which is not a JSON value.");
            else if (token is JValue { Value: double or float } number && !double.IsFinite((double)number))
                throw new FormatException("contains a number outside the range of a double.");
        }
        return (values, deepest);
    }

    /// <summary>
    /// Returns the token with the value types of JSON text. A document with dates, identifiers or other .NET
    /// values, or with a null or Char that Json.NET stores as a String, is copied first.
    /// </summary>
    internal static JToken Plain(JToken root)
    {
        static IEnumerable<JValue> Others(JToken root) => (root is JContainer document ? document.Descendants() : [root])
            .OfType<JValue>().Where(value => value.Type is not (JTokenType.Integer or JTokenType.Float or JTokenType.Boolean or
                JTokenType.Null) && value is not { Type: JTokenType.String, Value: string });

        if (!Others(root).Any()) return root;
        var copy = root.DeepClone();
        foreach (var value in Others(copy))
        {
            var text = JsonScalar.AsString(value);
            // Json.NET keeps the type String when null replaces null.
            value.Value = false;
            value.Value = text;
        }
        return copy;
    }

    /// <summary>Checks the depth of an edited document, so that every result is a valid input.</summary>
    internal static JToken CheckResult(JToken result)
    {
        try { Measure(result); }
        catch (FormatException error) { throw new InvalidOperationException($"The result {error.Message}"); }
        return result;
    }
}
