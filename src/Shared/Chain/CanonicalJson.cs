using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Super.Shared;

// RFC 8785, the JSON Canonicalization Scheme. Two programs that agree on the values of a document get the
// same bytes from it, so they can compare digests. docs/audit-trail.md describes it. Stored digests depend
// on this output. Never change it.
internal static class CanonicalJson
{
    private const int MaxDepth = 64;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] From(string json) => From(Encoding.UTF8.GetBytes(json));

    /// <summary>The canonical form. A repeated name, half a surrogate pair or a number outside double is a <see cref="FormatException"/>.</summary>
    internal static byte[] From(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            var text = new StringBuilder();
            Write(document.RootElement, text);
            return Utf8.GetBytes(text.ToString());
        }
        // GetString throws InvalidOperationException for text that is not valid Unicode.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or EncoderFallbackException)
        {
            throw new FormatException("The JSON has no canonical form.");
        }
    }

    private static void Write(JsonElement value, StringBuilder text)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                // Order by UTF-16 code units, which is what an ordinal comparison does in .NET.
                var fields = value.EnumerateObject().OrderBy(field => field.Name, StringComparer.Ordinal).ToArray();
                text.Append('{');
                for (int i = 0; i < fields.Length; i++)
                {
                    if (i > 0)
                    {
                        if (fields[i].Name == fields[i - 1].Name) throw new FormatException("The JSON repeats a name.");
                        text.Append(',');
                    }
                    Write(fields[i].Name, text);
                    text.Append(':');
                    Write(fields[i].Value, text);
                }
                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                int index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (index++ > 0) text.Append(',');
                    Write(item, text);
                }
                text.Append(']');
                break;
            case JsonValueKind.String: Write(value.GetString()!, text); break;
            case JsonValueKind.Number: Write(value.GetDouble(), text); break;
            default: text.Append(value.GetRawText()); break;
        }
    }

    private static void Write(string value, StringBuilder text)
    {
        text.Append('"');
        foreach (char c in value)
            _ = c switch
            {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\b' => text.Append("\\b"),
                '\t' => text.Append("\\t"),
                '\n' => text.Append("\\n"),
                '\f' => text.Append("\\f"),
                '\r' => text.Append("\\r"),
                < ' ' => text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)),
                _ => text.Append(c)
            };
        text.Append('"');
    }

    // The number format of ECMAScript. .NET gives the same shortest digits but places the point differently.
    internal static void Write(double value, StringBuilder text)
    {
        if (!double.IsFinite(value)) throw new FormatException("JSON has no such number.");
        if (value == 0)
        {
            text.Append('0');
            return;
        }
        if (value < 0) text.Append('-');
        string shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        int split = shortest.IndexOf('E');
        int exponent = split < 0 ? 0 : int.Parse(shortest.AsSpan(split + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string mantissa = split < 0 ? shortest : shortest[..split];
        int dot = mantissa.IndexOf('.');
        string digits = mantissa.Replace(".", "");
        // The position of the point relative to the first digit that counts.
        int point = (dot < 0 ? mantissa.Length : dot) + exponent - (digits.Length - digits.TrimStart('0').Length);
        digits = digits.Trim('0');

        if (point is > 0 and <= 21)
        {
            if (digits.Length <= point) text.Append(digits).Append('0', point - digits.Length);
            else text.Append(digits, 0, point).Append('.').Append(digits, point, digits.Length - point);
        }
        else if (point is > -6 and <= 0) text.Append("0.").Append('0', -point).Append(digits);
        else
        {
            text.Append(digits[0]);
            if (digits.Length > 1) text.Append('.').Append(digits, 1, digits.Length - 1);
            text.Append('e').Append(point > 0 ? "+" : "").Append((point - 1).ToString(CultureInfo.InvariantCulture));
        }
    }
}
