using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.DataProtection.Activities;

#pragma warning disable SUPEREXP001 // The detectors are an experimental Abstractions contract.
/// <summary>
/// Searches a text for Redact Text. JSON can write "@" as \u0040 and joins a line break to the next
/// word as \n, so the detectors get each name and value the way a JSON reader sees it, as in telemetry.
/// All positions refer to the original text, and everything outside the findings stays as it was.
/// </summary>
internal sealed class TextRedaction
{
    // Text in a JSON string can be JSON again. Telemetry reads the same number of levels.
    private const int MaxNesting = 4;
    // The detectors withhold a longer text.
    private const int MaxLength = 1_000_000;

    private static readonly Regex UnicodeEscape = new(@"\\u[0-9A-Fa-f]{4}", RegexOptions.CultureInvariant);
    private static readonly JsonDocumentOptions Reader = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>New text for a range. It can be longer than the finding, because a number becomes a JSON string.</summary>
    private readonly record struct Edit(int Index, int Length, string Text);

    private List<RedactionMatch> _findings = new();
    private List<Edit> _edits = new();

    /// <param name="All">The selected detectors and the patterns.</param>
    /// <param name="Patterns">Only the patterns, or null without any.</param>
    /// <param name="Stop">Ends the search of the whole text, however many values it has.</param>
    private sealed record Rules(RedactionDetectors All, RedactionDetectors? Patterns, CancellationToken Stop)
    {
        internal IReadOnlyList<RedactionMatch> Find(string text) => All.Find(text, Stop);
    }

    /// <param name="text">Text to search.</param>
    /// <param name="all">The selected detectors and the patterns.</param>
    /// <param name="patterns">Only the patterns, or null without any.</param>
    /// <param name="limit">Time for the whole text. Each detector has its own limit for one value.</param>
    internal static (string Text, IReadOnlyList<RedactionMatch> Findings) Run(string text, RedactionDetectors all, RedactionDetectors? patterns, TimeSpan limit)
    {
        using var stop = new CancellationTokenSource(limit);
        TextRedaction result;
        try { result = Search(text, new(all, patterns, stop.Token), 0); }
        catch (OperationCanceledException) { result = Withhold(text); }
        return (result.Apply(text), result._findings);
    }

    private static TextRedaction Withhold(string text) => Plain(text, [new("limit", 0, text.Length)]);

    private static bool IsWithheld(IReadOnlyList<RedactionMatch> findings, string text) =>
        findings.Count == 1 && findings[0].Detector == "limit" && findings[0].Length == text.Length;

    private static TextRedaction Search(string text, Rules rules, int nesting)
    {
        if (LooksLikeJson(text) && text.Length <= MaxLength)
        {
            // Each level can hide a value behind more escapes, so a deeper text cannot be checked.
            if (nesting > MaxNesting) return Withhold(text);
            if (IsJson(text))
            {
                var result = SearchJson(text, rules, nesting);
                // An expression can also cover several values, or a name together with its value. The built-in
                // detectors never do. In the text as written they would only find parts of an escape sequence.
                if (rules.Patterns != null && !IsWithheld(result._findings, text))
                    result.Merge(rules.Patterns.Find(text, rules.Stop).Select(match => WholeEscapes(match, text)).ToArray(), text);
                return result;
            }
            // Cut off or several documents. An escaped value would stay in the text without a finding.
            if (UnicodeEscape.IsMatch(text)) return Withhold(text);
        }
        return Plain(text, rules.Find(text));
    }

    // Half of an escape sequence, such as the backslash of \u0020, would leave a text that is no JSON.
    private static RedactionMatch WholeEscapes(RedactionMatch match, string text)
    {
        int start = Escape(match.Index)?.Start ?? match.Index, end = match.Index + match.Length;
        end = Escape(end)?.End ?? end;
        return match with { Index = start, Length = end - start };

        // The sequence that starts before this position and ends after it.
        (int Start, int End)? Escape(int index)
        {
            for (int i = Math.Max(0, index - 5); i < index; i++)
            {
                if (text[i] != '\\') continue;
                int first = i;
                while (first > 0 && text[first - 1] == '\\') first--;
                int end = i + (i + 1 < text.Length && text[i + 1] == 'u' ? 6 : 2);
                // Every second backslash is itself escaped.
                if ((i - first) % 2 == 0 && index < end) return (i, Math.Min(end, text.Length));
            }
            return null;
        }
    }

    private static TextRedaction Plain(string text, IReadOnlyList<RedactionMatch> matches) => new()
    {
        _findings = matches.ToList(),
        _edits = matches.Select(match => new Edit(match.Index, match.Length, match.Mask(text))).ToList()
    };

    private static bool LooksLikeJson(string text)
    {
        var start = text.AsSpan().TrimStart(" \t\r\n\uFEFF\u200B");
        return start.Length > 1 && (start[0] is '{' or '[' or '"' || start[0] == '/' && start[1] is '/' or '*');
    }

    // A parser error is slow, and a long list can hold thousands of values such as "{0} items" or
    // "[INFO] started". Looking at both ends first avoids nearly all of these errors.
    private static bool IsJson(string text)
    {
        var trimmed = text.AsSpan().Trim(" \t\r\n\uFEFF\u200B");
        var rest = trimmed[1..].TrimStart();
        // A comment can follow the document.
        bool comment = trimmed.EndsWith("*/") || trimmed[(trimmed.LastIndexOfAny('\r', '\n') + 1)..].IndexOf("//") >= 0;
        bool plausible = rest.Length > 0 && trimmed[0] switch
        {
            '{' => (comment || trimmed[^1] == '}') && rest[0] is ('"' or '}' or '/'),
            '[' => (comment || trimmed[^1] == ']') && rest[0] is ('"' or '[' or ']' or '{' or '/' or '-' or 't' or 'f' or 'n' or (>= '0' and <= '9')),
            '"' => comment || trimmed[^1] == '"',
            _ => true
        };
        if (!plausible) return false;
        try
        {
            using var document = JsonDocument.Parse(text.AsMemory().TrimStart("\uFEFF\u200B"), Reader);
            return true;
        }
        // The text is not JSON, or holds half of a surrogate pair.
        catch (Exception error) when (error is JsonException or ArgumentException) { return false; }
    }

    // The text is valid JSON, so looking for the ends of strings, comments and numbers is enough.
    private static TextRedaction SearchJson(string text, Rules rules, int nesting)
    {
        var result = new TextRedaction();
        for (int i = 0; i < text.Length; i++)
        {
            int start = i;
            if (text[i] == '"')
            {
                while (text[++i] != '"')
                    if (text[i] == '\\') i++;
                result.AddString(text, start + 1, i, rules, nesting);
            }
            else if (text[i] == '/')
            {
                bool block = text[i + 1] == '*';
                start += 2;
                int end = block ? text.IndexOf("*/", start, StringComparison.Ordinal) : text.IndexOfAny(['\r', '\n'], start);
                if (end < 0) end = text.Length;
                // Without the slashes and stars, which a finding must not remove.
                foreach (var match in rules.Find(text[start..end]))
                    result.Add(match with { Index = start + match.Index }, "[redacted]");
                i = block ? end + 1 : end;
            }
            else if (text[i] is '-' or >= '0' and <= '9')
            {
                while (i + 1 < text.Length && text[i + 1] is '-' or '+' or '.' or 'e' or 'E' or >= '0' and <= '9') i++;
                string number = text[start..(i + 1)];
                var matches = rules.Find(number);
                if (matches.Count == 0) continue;
                result._findings.AddRange(matches.Select(match => match with { Index = start + match.Index }));
                // Only a string can hold the mask.
                result._edits.Add(new(start, number.Length, '"' + RedactedText.Replace(number, matches) + '"'));
            }
        }
        return result;
    }

    private void AddString(string text, int start, int end, Rules rules, int nesting)
    {
        var (value, positions) = Decode(text, start, end);
        var inner = Search(value, rules, nesting + 1);
        (int Index, int Length) Original(int index, int length)
        {
            int first = positions?[index] ?? start + index;
            return (first, (positions?[index + length] ?? start + index + length) - first);
        }
        foreach (var match in inner._findings)
        {
            var (index, length) = Original(match.Index, match.Length);
            _findings.Add(new(match.Detector, index, length));
        }
        foreach (var edit in inner._edits)
        {
            var (index, length) = Original(edit.Index, edit.Length);
            _edits.Add(new(index, length, edit.Text.Replace("\\", "\\\\").Replace("\"", "\\\"")));
        }
    }

    // Positions holds the place of each character in the original text, and the end as the last entry.
    private static (string Value, int[]? Positions) Decode(string text, int start, int end)
    {
        if (text.IndexOf('\\', start, end - start) < 0) return (text[start..end], null);
        var value = new StringBuilder(end - start);
        var positions = new List<int>(end - start + 1);
        for (int i = start; i < end; i++)
        {
            positions.Add(i);
            char c = text[i];
            if (c == '\\')
            {
                c = text[++i];
                if (c == 'u')
                {
                    c = (char)Convert.ToUInt16(text.Substring(i + 1, 4), 16);
                    i += 4;
                }
                else c = c switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => c };
            }
            value.Append(c);
        }
        positions.Add(end);
        return (value.ToString(), positions.ToArray());
    }

    private void Add(RedactionMatch match, string replacement)
    {
        _findings.Add(match);
        _edits.Add(new(match.Index, match.Length, replacement));
    }

    // Adds matches in the whole text. One inside a hidden finding says nothing new. A card stays partly readable.
    private void Merge(IReadOnlyList<RedactionMatch> matches, string text)
    {
        if (IsWithheld(matches, text)) (_findings, _edits) = (new(), new());
        foreach (var match in matches)
        {
            int start = match.Index, end = start + match.Length;
            if (_findings.Exists(one => one.Detector != "card" && one.Index <= start && one.Index + one.Length >= end)) continue;
            bool Touches(int index, int length) => index < end && index + length > start;
            var touched = _edits.FindAll(one => Touches(one.Index, one.Length));
            if (touched.Count > 0)
            {
                // An earlier match can have widened an edit and moved it to the end of the list.
                start = Math.Min(start, touched.Min(one => one.Index));
                end = Math.Max(end, touched.Max(one => one.Index + one.Length));
                _findings.RemoveAll(one => Touches(one.Index, one.Length));
                _edits.RemoveAll(one => Touches(one.Index, one.Length));
            }
            Add(new(touched.Count > 0 ? "overlap" : match.Detector, start, end - start), "[redacted]");
        }
        _findings.Sort((a, b) => a.Index.CompareTo(b.Index));
        _edits.Sort((a, b) => a.Index.CompareTo(b.Index));
    }

    private string Apply(string text)
    {
        if (_edits.Count == 0) return text;
        var result = new StringBuilder(text.Length);
        int start = 0;
        foreach (var edit in _edits)
        {
            result.Append(text, start, edit.Index - start).Append(edit.Text);
            start = edit.Index + edit.Length;
        }
        return result.Append(text, start, text.Length - start).ToString();
    }
}
#pragma warning restore SUPEREXP001
