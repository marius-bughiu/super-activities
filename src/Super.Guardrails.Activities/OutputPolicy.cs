using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.Guardrails.Activities;

#pragma warning disable SUPEREXP001 // The shared detectors are an experimental Abstractions contract.
internal sealed class OutputPolicy
{
    private static readonly OutputPolicy Default = new();
    private static readonly OutputPolicy Invalid = new() { _maximum = 0 };
    private readonly HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _urls = new(StringComparer.Ordinal);
    private int _maximum = 8192;
    internal IRedactionDetector Detector { get; private set; } = RedactionDetectors.Default;

    // Identify candidates in plain prose. Validate the entire containing token, never just
    // an approved substring. Look past format marks for detection only. The allow-list
    // still checks the original token, so removing invisible text cannot authorize it.
    private static readonly Regex LinkHint = new(
        @"//|\\|%[0-9a-f]{2}|[\uFF0F\u2215\u2044]|(?<=[\p{L}\p{N}_.-])\p{Cf}*\.(?:\p{Cf}*\p{L}){2}" +
        @"|(?<=[\p{L}\p{N}])\p{Cf}*[\u3002\uFF0E\uFF61\u2024]\p{Cf}*(?=[\p{L}\p{N}])" +
        @"|\b(?:localhost\b|https?:|[a-z][a-z0-9+.-]{0,31}:(?=\S)|(?:[0-9]{1,3}\.){3}[0-9]{1,3}\b)|\[[0-9a-f]*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private OutputPolicy() { }

    internal static OutputPolicy Read(IActivitiesSettingsReader? settings)
    {
        try
        {
            return settings != null && settings.TryGetValue(GuardrailsSettingKeys.OutputPolicy, out string json)
                ? Parse(json) : Default;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return Invalid; }
    }

    internal static string Validate(string? json)
    {
        try { Parse(json); return string.Empty; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Neither JSON nor regular expression diagnostics are safe to display.
            return "Check the output policy JSON, limits, exact domains, HTTPS URLs and regular expressions.";
        }
    }

    private static OutputPolicy Parse(string? json)
    {
        if (json?.Length > 16_384) throw new FormatException();
        if (string.IsNullOrWhiteSpace(json)) return Default;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        var result = new OutputPolicy();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in document.RootElement.EnumerateObject())
        {
            if (!seen.Add(field.Name)) throw new FormatException();
            switch (field.Name)
            {
                case "maxLength":
                    result._maximum = field.Value.GetInt32();
                    if (result._maximum is < 1 or > 65_536) throw new FormatException();
                    break;
                case "allowedDomains":
                    foreach (var domain in Strings(field.Value, 64))
                        if (!Host(domain) || !result._domains.Add(domain)) throw new FormatException();
                    break;
                case "allowedUrls":
                    foreach (var url in Strings(field.Value, 64))
                        if (HttpsHost(url) == null || !result._urls.Add(url)) throw new FormatException();
                    break;
                case "secretPatterns":
                    result.Detector = new RedactionDetectors(Strings(field.Value, 8));
                    break;
                default: throw new FormatException();
            }
        }
        return result;

        static IEnumerable<string> Strings(JsonElement values, int count)
        {
            if (values.GetArrayLength() > count) throw new FormatException();
            foreach (var value in values.EnumerateArray()) yield return value.GetString() ?? throw new FormatException();
        }
    }

    internal string[] Check(string text)
    {
        if (_maximum == 0) return ["output.invalid-policy"];
        if (text.Length > _maximum) return ["output.length"];
        var violations = new List<string>(2);
        try
        {
            if (BlockedLink(text)) violations.Add("output.url");
        }
        catch (RegexMatchTimeoutException) { violations.Add("output.url"); }
        if (Detector.Find(text).Count > 0) violations.Add("output.sensitive");
        return violations.ToArray();
    }

    private bool BlockedLink(string text)
    {
        for (int cursor = 0; cursor < text.Length;)
        {
            var match = LinkHint.Match(text, cursor);
            if (!match.Success) break;
            int start = match.Index;
            while (start > cursor && !char.IsWhiteSpace(text[start - 1])) start--;
            cursor = match.Index + match.Length;
            while (cursor < text.Length && !char.IsWhiteSpace(text[cursor])) cursor++;
            string token = text[start..cursor];
            if (token.Length >= 2 && (token[0], token[^1]) is ('(', ')') or ('<', '>') or ('[', ']') or
                ('"', '"') or ('\'', '\''))
                token = token[1..^1];
            if (HttpsHost(token) is { } host)
            {
                if (!_domains.Contains(host) && !_urls.Contains(token)) return true;
            }
            else
            {
                // A plain domain may end a sentence. Never shorten an exact URL to make it match.
                if (token.Length > 0 && token[^1] is '.' or ',' or '!' or ';') token = token[..^1];
                if (!Host(token) || !_domains.Contains(token)) return true;
            }
        }
        return false;
    }

    // A small literal grammar avoids the scheme, escaping and path transformations of a URI parser.
    private static string? HttpsHost(string value)
    {
        const string prefix = "https://";
        if (value.Length > 2048 || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        int slash = value.IndexOf('/', prefix.Length);
        string host = value[prefix.Length..(slash < 0 ? value.Length : slash)];
        if (!Host(host)) return null;
        if (slash >= 0)
        {
            var path = value[slash..];
            if (path.Any(c => !Letter(c) && !Digit(c) && c is not ('/' or '.' or '-' or '_' or '~')) ||
                path.Contains("//", StringComparison.Ordinal) || path.Split('/').Any(s => s is "." or "..")) return null;
        }
        return host;
    }

    private static bool Host(string name)
    {
        if (name.Length is < 4 or > 253) return false;
        var labels = name.Split('.');
        return labels.Length >= 2 && labels[^1].Length >= 2 && labels[^1].All(Letter) &&
            labels.All(label => label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-' &&
                !label.StartsWith("xn--", StringComparison.OrdinalIgnoreCase) &&
                label.All(c => Letter(c) || Digit(c) || c == '-'));
    }

    private static bool Letter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    private static bool Digit(char c) => c is >= '0' and <= '9';
}
#pragma warning restore SUPEREXP001
