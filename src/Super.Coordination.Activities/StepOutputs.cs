using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Super.Coordination.Activities;

/// <summary>
/// Text form of the outputs of a step. It keeps the type next to each value, so a skipped step returns
/// exactly what the finished one stored. The text is plain ASCII and fits every database encoding.
/// </summary>
internal static class StepOutputs
{
    internal const string Description = "Plain values to return when the step is skipped. The server stores them as readable text without the redaction policy, so leave out secrets and avoid personal data.";
    internal const int MaxLength = 16 * 1024;

    private static readonly Encoding Strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private const string Time = "yyyy-MM-ddTHH:mm:ss.fffffff";

    internal static string Write(IEnumerable<KeyValuePair<string, object>> values, SecretNames? secrets = null)
    {
        secrets ??= new();
        using var stream = new MemoryStream();
        long length = 0;
        // Quotes and escapes come on top. Do not copy a large text that cannot fit without them.
        void Count(string text) { if ((length += text.Length) > MaxLength) throw TooLong(); }
        // The default encoder needs six characters for each quote, which would halve the room for JSON text.
        using (var json = new Utf8JsonWriter(stream, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            foreach (var (name, value) in values)
            {
                Count(name);
                if (secrets.Match(name))
                    throw new StepOutputException($"The output '{name}' has the name of a secret. Read secrets again instead of storing them.");
                var (type, text) = Encode(name, value);
                Count(text);
                try { _ = Strict.GetByteCount(name) + Strict.GetByteCount(text); }
                catch (EncoderFallbackException) { throw new StepOutputException($"The output '{name}' contains an incomplete Unicode character."); }
                json.WriteStartArray(name);
                json.WriteStringValue(type);
                json.WriteStringValue(text);
                json.WriteEndArray();
                if (json.BytesCommitted + json.BytesPending > MaxLength) break;
            }
            json.WriteEndObject();
        }
        var stored = new StringBuilder();
        foreach (var letter in Strict.GetString(stream.ToArray()))
            if (letter <= '~') stored.Append(letter);
            else stored.Append(CultureInfo.InvariantCulture, $"\\u{(int)letter:X4}");
        return stored.Length <= MaxLength ? stored.ToString() : throw TooLong();
    }

    private static StepOutputException TooLong() =>
        new($"The outputs need more than {MaxLength / 1024} KB. Store an ID or a path instead of the content.");

    private static (string Type, string Text) Encode(string name, object? value) => value switch
    {
        null => ("null", ""),
        string text => ("string", text),
        bool flag => ("bool", flag ? "true" : "false"),
        int number => ("int", number.ToString(CultureInfo.InvariantCulture)),
        long number => ("long", number.ToString(CultureInfo.InvariantCulture)),
        double number => ("double", number.ToString("R", CultureInfo.InvariantCulture)),
        decimal number => ("decimal", number.ToString(CultureInfo.InvariantCulture)),
        // The kind stands next to the clock time, because a local time must not move on a robot in another zone.
        DateTime time => ("date" + (int)time.Kind, time.ToString(Time, CultureInfo.InvariantCulture)),
        DateTimeOffset time => ("offset", time.ToString("O", CultureInfo.InvariantCulture)),
        // SecureString, credentials and byte arrays end here as well.
        _ => throw new StepOutputException($"The output '{name}' has the type {value.GetType().Name}. Only String, Boolean, Int32, Int64, " +
            "Double, Decimal, DateTime and DateTimeOffset can be stored. Convert other values to JSON text.")
    };

    internal static Dictionary<string, object> Read(string? stored)
    {
        var values = new Dictionary<string, object>();
        if (stored is null) return values;
        try
        {
            using var json = JsonDocument.Parse(stored);
            foreach (var one in json.RootElement.EnumerateObject())
                values.Add(one.Name, Decode(one.Value[0].GetString()!, one.Value[1].GetString()!)!);
            return values;
        }
        // The text of the parser could repeat a value.
        catch (Exception) { throw new StepOutputException("The stored outputs cannot be read. A newer version of this package may have written them."); }
    }

    private static object? Decode(string type, string text) => type switch
    {
        "null" => null,
        "string" => text,
        "bool" => bool.Parse(text),
        "int" => int.Parse(text, CultureInfo.InvariantCulture),
        "long" => long.Parse(text, CultureInfo.InvariantCulture),
        "double" => double.Parse(text, CultureInfo.InvariantCulture),
        "decimal" => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture),
        "date0" or "date1" or "date2" => DateTime.SpecifyKind(DateTime.ParseExact(text, Time, CultureInfo.InvariantCulture), (DateTimeKind)(type[4] - '0')),
        "offset" => DateTimeOffset.ParseExact(text, "O", CultureInfo.InvariantCulture),
        _ => throw new FormatException()
    };
}
