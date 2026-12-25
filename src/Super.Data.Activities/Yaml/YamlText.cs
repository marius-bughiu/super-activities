using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Super.Shared;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Super.Data.Activities;

/// <summary>Converts between YAML text, JSON text and tokens. YAML never selects a .NET type.</summary>
internal static class YamlText
{
    internal const int MaxDepth = 64;
    private const int MaxBytes = 16 << 20;
    // Aliases can repeat content, so the result has its own limit.
    private static readonly YamlLimits Bounds = new(MaxDepth, 1_000_000, 64 << 20);

    internal static string ReadFile(string path) => StrictText.ReadFile(path, "YAML", MaxBytes);

    /// <summary>JSON text of the only document, or an array of all documents. An empty text is null.</summary>
    internal static string ToJson(string yaml, bool allDocuments, bool indented, CancellationToken cancellation = default)
    {
        if (yaml.Length > MaxBytes) throw new ArgumentException($"The YAML text is longer than {MaxBytes} characters.");
        try
        {
            var documents = YamlJson.Read(new StringReader(yaml), Bounds, cancellation);
            if (!allDocuments && documents.Count > 1) throw new FormatException($"has {documents.Count} documents. Turn on AllDocuments to read them as an array");
            using var buffer = new MemoryStream();
            // Keep letters of all languages readable. The text is not part of a web page.
            using (var json = new Utf8JsonWriter(buffer, new() { Indented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                if (allDocuments) json.WriteStartArray();
                else if (documents.Count == 0) json.WriteNullValue();
                for (int i = 0; i < documents.Count; i++) documents.Write(json, i, cancellation);
                if (allDocuments) json.WriteEndArray();
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (FormatException error) { throw new FormatException($"The YAML text {error.Message.TrimEnd('.')}."); }
    }

    /// <summary>Parses JSON text into tokens. A number that .NET cannot keep exactly is an error, and dates stay text.</summary>
    internal static JToken ToToken(string json, CancellationToken cancellation = default)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth + 1 });
        try { return Token(document.RootElement); }
        catch (FormatException error) { throw new FormatException($"The YAML text {error.Message}."); }

        JToken Token(JsonElement value)
        {
            cancellation.ThrowIfCancellationRequested();
            return value.ValueKind switch
            {
                JsonValueKind.Object => new JObject(value.EnumerateObject().Select(one => new JProperty(one.Name, Token(one.Value)))),
                JsonValueKind.Array => new JArray(value.EnumerateArray().Select(Token)),
                JsonValueKind.String => new JValue(value.GetString()),
                JsonValueKind.True => new JValue(true),
                JsonValueKind.False => new JValue(false),
                JsonValueKind.Number => ExactNumber.Read(value.GetRawText()) switch
                {
                    long whole => new JValue(whole),
                    BigInteger large => new JValue((object)large),
                    double real => new JValue(real),
                    decimal exact => new JValue(exact),
                    _ => throw new FormatException()
                },
                _ => JValue.CreateNull()
            };
        }
    }

    /// <summary>Writes a token, a dictionary, a list or JSON text as one YAML document.</summary>
    internal static string FromValue(object value, CancellationToken cancellation = default)
    {
        string json;
        try { json = value as string ?? Serialize(value is JToken token ? token : JToken.FromObject(value)); }
        catch (Newtonsoft.Json.JsonException) { throw new ArgumentException($"Value of type {value.GetType()} cannot be converted to YAML. Use a JToken, a dictionary, a list or JSON text."); }
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth }); }
        catch (System.Text.Json.JsonException) { throw new ArgumentException($"Value must be one JSON value with at most {MaxDepth} levels, without NaN or infinity."); }
        using (document)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            // The text is the same on every system. The emitter replaces the line end of the writer with its own setting.
            var emitter = new Emitter(output, new EmitterSettings(bestIndent: 2, bestWidth: int.MaxValue, isCanonical: false, maxSimpleKeyLength: 1024, newLine: "\n"));
            emitter.Emit(new StreamStart());
            emitter.Emit(new DocumentStart());
            Emit(emitter, document.RootElement, cancellation);
            emitter.Emit(new DocumentEnd(isImplicit: true));
            emitter.Emit(new StreamEnd());
            return output.ToString();
        }
    }

    private static string Serialize(JToken token)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = new JsonTextWriter(text) { FloatFormatHandling = FloatFormatHandling.Symbol };
        token.WriteTo(writer, []);
        writer.Flush();
        return text.ToString();
    }

    private static void Emit(Emitter emitter, JsonElement value, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                emitter.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, true, value.EnumerateObject().Any() ? MappingStyle.Block : MappingStyle.Flow));
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in value.EnumerateObject())
                {
                    if (!names.Add(member.Name)) throw new ArgumentException("Value has the same property twice in one object.");
                    Text(emitter, member.Name, isKey: true);
                    Emit(emitter, member.Value, cancellation);
                }
                emitter.Emit(new MappingEnd());
                break;
            case JsonValueKind.Array:
                emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, value.GetArrayLength() > 0 ? SequenceStyle.Block : SequenceStyle.Flow));
                foreach (var item in value.EnumerateArray()) Emit(emitter, item, cancellation);
                emitter.Emit(new SequenceEnd());
                break;
            case JsonValueKind.String: Text(emitter, value.GetString()!, isKey: false); break;
            // Numbers, true, false and null look the same in both formats.
            default: emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, value.GetRawText(), ScalarStyle.Plain, true, false)); break;
        }
    }

    // Older parsers read words such as no, on or 1_000 and dates as other types. Quote everything that is not plainly a text.
    private static readonly Regex Plain = new(@"\A[A-Za-z_][A-Za-z0-9_./@+-]*(?: [A-Za-z0-9_./@+-]+)*\z");
    private static readonly Regex Word = new(@"\A(?:null|true|false|yes|no|on|off|y|n|nan|inf)\z", RegexOptions.IgnoreCase);

    private static void Text(Emitter emitter, string text, bool isKey)
    {
        bool plain = Plain.IsMatch(text) && !Word.IsMatch(text);
        // A block keeps scripts and certificates readable. It cannot hold trailing spaces or control characters.
        bool block = !isKey && text.Contains('\n') && !text.Contains(" \n") && text[0] is not (' ' or '\n') && text.All(one => one == '\n' || !char.IsControl(one) && one is not ('\u0085' or '\u2028' or '\u2029' or '\uFEFF') && !char.IsSurrogate(one));
        emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, text, plain ? ScalarStyle.Plain : block ? ScalarStyle.Literal : ScalarStyle.DoubleQuoted, plain, !plain));
    }
}
