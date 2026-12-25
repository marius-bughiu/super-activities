using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.Cli.Trace;

/// <summary>
/// Text of a run for a terminal, a file or a model. The run filtered it already. Its rules can have been weaker, and
/// anybody who can write to the store can add records.
/// </summary>
internal static partial class SafeText
{
    internal const string Redacted = "[redacted]";
    private const int MaxText = 1_000_000;
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static string? Of(string? text, int limit = 200) => string.IsNullOrEmpty(text) ? null : Clean(WithholdNames(text, false), limit);

    /// <summary>A name that is only useful unchanged, such as a file or an IdRef.</summary>
    internal static string? Exact(string? text) => Of(text) == text && text?.Length > 0 ? text : null;

    internal static string Value(string name, string value) =>
        SensitiveNames.Match(name) ? Redacted : value.Length == 0 ? "" : Clean(WithholdNames(value, true), 200);

    private static string Clean(string text, int limit)
    {
#pragma warning disable SUPEREXP001 // The detectors are an experimental Abstractions contract.
        text = RedactedText.Replace(text, RedactionDetectors.Default.Find(text));
#pragma warning restore SUPEREXP001
        return Printable.Clean(text.ReplaceLineEndings(" "), limit);
    }

    /// <summary>
    /// Withholds what a sensitive name in JSON stands for. A message can be or quote the body of an answer. Cut text is
    /// no JSON any more, so a sensitive name withholds all of it.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="value">An argument or a variable. In brackets it can also be a pair, such as [Password, x].</param>
    private static string WithholdNames(string text, bool value)
    {
        if (text.Length > MaxText) return Redacted;
        if (value && text.TrimStart().StartsWith('[') || JsonStart().IsMatch(text))
        {
            try
            {
                var node = JsonNode.Parse(text, documentOptions: new() { MaxDepth = 32 });
                Withhold(node);
                return node!.ToJsonString(Relaxed);
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
            {
                if (Sensitive(text)) return Redacted;
            }
        }
        return QuotedPair().Replace(text, match => Sensitive(match.Groups["name"].Value) ? match.Groups["head"].Value + $"\"{Redacted}\"" : match.Value);
    }

    // An escape can spell any name.
    private static bool Sensitive(string name) => SensitiveNames.Match(name) || name.Contains("\\u", StringComparison.OrdinalIgnoreCase);

    private static void Withhold(JsonNode? node)
    {
        if (node is JsonArray list)
            for (int i = 0; i < list.Count; i++)
                if (Text(list[i]) is { } text) list[i] = WithholdNames(text, true);
                else Withhold(list[i]);
        if (node is not JsonObject owner) return;
        // {"Name":"Password","Value":"x"} names the secret in a value.
        bool labelled = owner.Any(item => IsAny(item.Key, "Key", "Name") && Text(item.Value) is { } label && SensitiveNames.Match(label));
        foreach (string name in owner.Select(item => item.Key).ToArray())
            if (SensitiveNames.Match(name) || labelled && IsAny(name, "Value")) owner[name] = Redacted;
            else if (Text(owner[name]) is { } text) owner[name] = WithholdNames(text, true);
            else Withhold(owner[name]);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool IsAny(string name, params ReadOnlySpan<string> names)
    {
        foreach (string item in names)
            if (name.Equals(item, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Text in brackets, such as [Token] expired, is no JSON.
    [GeneratedRegex("""^\s*(?:\{|\[\s*(?:["'{\[\]0-9-]|true|false|null|$))""", RegexOptions.CultureInvariant)]
    private static partial Regex JsonStart();

    // "name": value inside other text. The end of an object, a list or a value with escaped quotes is not looked for, so the rest goes too.
    [GeneratedRegex("""(?<head>\\{0,64}"(?<name>(?:[^"\\]|\\u[0-9a-fA-F]{4})+)\\{0,64}"\s*:\s*)(?:"(?:[^"\\]|\\.)*"?|(?:\\+"|[\[{])[\s\S]*|[^\s,}\]"\\]+)""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex QuotedPair();
}
