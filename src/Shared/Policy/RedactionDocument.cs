using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>
/// The format of Super.Extensions.RedactionPolicy. The runtime filters with it, and a policy tightens it. Both use this one
/// reader, so that a policy can never repair a text that the runtime refuses.
/// </summary>
internal sealed class RedactionDocument
{
    internal const int MaxPatterns = 8, MaxPatternLength = 512;
    internal string? Id { get; private set; }
    internal string Mode { get; private set; } = "mask";
    internal bool AllowListOnly { get; private set; }
    internal List<string> Patterns { get; } = new();
    internal HashSet<string> Properties { get; } = new(StringComparer.Ordinal);

    /// <exception cref="FormatException">The text is not a valid redaction policy.</exception>
    internal static RedactionDocument Parse(string json)
    {
        if (json.Length > 16_384) throw new FormatException();
        var result = new RedactionDocument();
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(field.Name)) throw new FormatException();
                var value = field.Value;
                switch (field.Name)
                {
                    case "id":
                        if (value.GetString() is not { } id || !Regex.IsMatch(id, @"\A[A-Za-z][A-Za-z0-9._-]{0,62}\z")) throw new FormatException();
                        result.Id = id;
                        break;
                    case "mode":
                        if (value.GetString() is not ("mask" or "drop" or "hmac")) throw new FormatException();
                        result.Mode = value.GetString()!;
                        break;
                    case "allowListOnly": result.AllowListOnly = value.GetBoolean(); break;
                    case "patterns":
                        result.Patterns.AddRange(value.EnumerateArray().Select(ReadText));
                        if (result.Patterns.Count > MaxPatterns || !result.Patterns.All(IsPattern)) throw new FormatException();
                        break;
                    case "properties":
                        foreach (var item in value.EnumerateArray())
                            if (!result.Properties.Add(ReadText(item))) throw new FormatException();
                        break;
                    default: throw new FormatException();
                }
            }
        }
        // A parser message can repeat the text.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException(); }
        return result;
    }

    internal static bool IsPattern(string pattern)
    {
        if (pattern.Length > MaxPatternLength) return false;
        try { _ = new Regex(pattern, RegexOptions.CultureInvariant); return true; }
        catch (ArgumentException) { return false; }
    }

    private static string ReadText(JsonElement element) =>
        element.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : throw new FormatException();
}
