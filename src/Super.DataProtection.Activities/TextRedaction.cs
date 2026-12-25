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
    private const string Hidden = "[redacted]";

    private static readonly Regex UnicodeEscape = new(@"\\u[0-9A-Fa-f]{4}", RegexOptions.CultureInvariant);
    // By default a document with more than 64 brackets around a value is an error. Here the length is the only limit.
    private static readonly JsonReaderOptions Reader = new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = MaxLength
    };
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);

    private readonly string _text;
    private readonly List<RedactionMatch> _findings;
    // Replacements in a plain text, in their order.
    private IReadOnlyList<Edit> _edits;
    // The names, values and comments of a JSON text, in their order. Null for a plain text.
    private readonly List<Part>? _parts;

    /// <summary>New text for a range.</summary>
    private readonly record struct Edit(int Index, int Length, string Text)
    {
        internal int End => Index + Length;
    }

    /// <summary>A name, value or comment. It is searched and hidden by itself, so the text around it stays JSON.</summary>
    /// <param name="Start">Start in the JSON text, without the quotation mark or the sign of a comment.</param>
    /// <param name="End">End in the JSON text.</param>
    /// <param name="Positions">Place of each character in the JSON text and the end, or null without an escape sequence.</param>
    /// <param name="Content">The text as a JSON reader sees it.</param>
    /// <param name="Bare">A number, true, false or null. Only a string can hold the mask.</param>
    private sealed record Part(int Start, int End, int[]? Positions, TextRedaction Content, bool Bare)
    {
        internal (int Start, int End) ToJson(int start, int end) =>
            Positions == null ? (Start + start, Start + end) : (Positions[start], Positions[end]);

        // Half of an escape sequence, such as the backslash of \u0020, counts as the whole sequence.
        internal (int Start, int End) ToContent(int start, int end)
        {
            (start, end) = (Math.Max(start, Start), Math.Min(end, End));
            if (Positions == null) return (start - Start, end - Start);
            (start, end) = (Array.BinarySearch(Positions, start), Array.BinarySearch(Positions, end));
            return (start < 0 ? ~start - 1 : start, end < 0 ? ~end : end);
        }

        internal IEnumerable<Edit> Edits()
        {
            if (Bare)
                return Content.HasEdits ? [new(Start, End - Start, '"' + Content.Apply() + '"')] : [];
            return Content.Edits().Select(edit =>
            {
                var (start, end) = ToJson(edit.Index, edit.End);
                return new Edit(start, end - start, edit.Text.Replace("\\", "\\\\").Replace("\"", "\\\""));
            });
        }
    }

    /// <param name="All">The selected detectors and the patterns.</param>
    /// <param name="Patterns">Only the patterns, or null without any.</param>
    /// <param name="Stop">Ends the search of the whole text, however many values it has.</param>
    private sealed record Rules(RedactionDetectors All, RedactionDetectors? Patterns, CancellationToken Stop)
    {
        internal IReadOnlyList<RedactionMatch> Find(string text) => All.Find(text, Stop);
    }

    // A plain text. A card number stays partly readable, but not in a comment.
    private TextRedaction(string text, IReadOnlyList<RedactionMatch> matches, bool comment = false)
    {
        (_text, _findings) = (text, new(matches));
        _edits = matches.Count == 0 ? [] : matches.Select(match => new Edit(match.Index, match.Length, comment ? Hidden : match.Mask(text))).ToArray();
    }

    private TextRedaction(string text, List<Part> parts) : this(text, Array.Empty<RedactionMatch>()) => _parts = parts;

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
        return (result.Apply(), result._findings);
    }

    private static TextRedaction Withhold(string text) => new(text, new RedactionMatch[] { new("limit", 0, text.Length) });

    private static TextRedaction Search(string text, Rules rules, int nesting)
    {
        if (LooksLikeJson(text) && text.Length <= MaxLength)
        {
            // Each level can hide a value behind more escapes, so a deeper text cannot be checked.
            if (nesting > MaxNesting) return Withhold(text);
            if (IsJson(text)) return SearchJson(text, rules, nesting);
            // Cut off or several documents. An escaped value would stay in the text without a finding.
            if (UnicodeEscape.IsMatch(text)) return Withhold(text);
        }
        return new(text, rules.Find(text));
    }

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
            // JsonDocument needs minutes for a text full of brackets.
            var reader = new Utf8JsonReader(Utf8.GetBytes(text.TrimStart('\uFEFF', '\u200B')), Reader);
            while (reader.Read()) { }
            return true;
        }
        // The text is not JSON, or holds half of a surrogate pair.
        catch (Exception error) when (error is JsonException or ArgumentException) { return false; }
    }

    // The text is valid JSON, so looking for the ends of strings, comments and words is enough.
    private static TextRedaction SearchJson(string text, Rules rules, int nesting)
    {
        var result = new TextRedaction(text, new List<Part>());
        for (int i = 0; i < text.Length; i++)
        {
            int start = i;
            if (text[i] == '"')
            {
                while (text[++i] != '"')
                    if (text[i] == '\\') i++;
                var (value, positions) = Decode(text, ++start, i);
                result.Add(new(start, i, positions, Search(value, rules, nesting + 1), false));
            }
            else if (text[i] == '/')
            {
                bool block = text[i + 1] == '*';
                start += 2;
                int end = block ? text.IndexOf("*/", start, StringComparison.Ordinal) : text.IndexOfAny(['\r', '\n'], start);
                if (end < 0) end = text.Length;
                string comment = text[start..end];
                result.Add(new(start, end, null, new(comment, rules.Find(comment), comment: true), false));
                i = block ? end + 1 : end;
            }
            else if (IsWord(text[i]))
            {
                while (i + 1 < text.Length && IsWord(text[i + 1])) i++;
                string word = text[start..(i + 1)];
                result.Add(new(start, i + 1, null, new(word, rules.Find(word)), true));
            }
        }
        // An expression can also match several values, or a name together with its value. The built-in detectors
        // never do. In the text as written they would only find parts of an escape sequence.
        var matches = rules.Patterns?.Find(text, rules.Stop) ?? [];
        if (matches.Count == 1 && matches[0].Detector == "limit") return Withhold(text);
        foreach (var match in matches)
        {
            rules.Stop.ThrowIfCancellationRequested();
            result.Hide(match);
        }
        result._findings.Sort((a, b) => a.Index.CompareTo(b.Index));
        return result;
    }

    // The signs of a number, true, false and null.
    private static bool IsWord(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'z' or 'E' or '-' or '+' or '.';

    private void Add(Part part)
    {
        _parts!.Add(part);
        foreach (var match in part.Content._findings)
        {
            var (start, end) = part.ToJson(match.Index, match.Index + match.Length);
            _findings.Add(new(match.Detector, start, end - start));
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

    // Adds a match in the text as written. One inside a hidden finding says nothing new. A card stays partly readable.
    private void Hide(RedactionMatch match)
    {
        int index = match.Index, end = index + match.Length;
        if (_findings.Exists(one => one.Detector != "card" && one.Index <= index && one.Index + one.Length >= end)
            || Hide(index, end) is not { } hidden) return;
        // One finding takes the place of all that it touches, with everything they have hidden.
        var (first, last) = (hidden.Start, hidden.End);
        _findings.RemoveAll(one =>
        {
            if (one.Index >= hidden.End || one.Index + one.Length <= hidden.Start) return false;
            (first, last) = (Math.Min(first, one.Index), Math.Max(last, one.Index + one.Length));
            return true;
        });
        _findings.Add(new(hidden.Again ? "overlap" : match.Detector, first, last - first));
    }

    // Hides a range together with each earlier edit that it touches. In JSON, the signs between the names and values stay.
    // Returns the new range and whether there was an earlier edit, or null if the range has nothing to hide.
    private (int Start, int End, bool Again)? Hide(int start, int end)
    {
        if (_parts == null)
        {
            // In JSON, an emoji can be two escape sequences, and an expression can match one of them.
            if (start > 0 && char.IsSurrogatePair(_text, start - 1)) start--;
            if (end < _text.Length && char.IsSurrogatePair(_text, end - 1)) end++;
            var touched = _edits.Where(one => one.Index < end && one.End > start).ToArray();
            if (touched.Length > 0) (start, end) = (Math.Min(start, touched[0].Index), Math.Max(end, touched[^1].End));
            _edits = _edits.Except(touched).Append(new(start, end - start, Hidden)).OrderBy(one => one.Index).ToArray();
            return (start, end, touched.Length > 0);
        }
        (int Start, int End, bool Again)? hidden = null;
        for (int i = Math.Max(0, _parts.FindIndex(part => part.End > start)); i < _parts.Count && _parts[i].Start < end; i++)
        {
            var (from, to) = _parts[i].ToContent(start, end);
            if (from >= to || _parts[i].Content.Hide(from, to) is not { } inner) continue;
            var (first, last) = _parts[i].ToJson(inner.Start, inner.End);
            hidden = (Math.Min(hidden?.Start ?? start, first), Math.Max(hidden?.End ?? end, last), hidden?.Again == true || inner.Again);
        }
        return hidden;
    }

    private bool HasEdits => _parts?.Exists(part => part.Content.HasEdits) ?? _edits.Count > 0;

    private IEnumerable<Edit> Edits() => _parts?.SelectMany(part => part.Edits()) ?? _edits;

    private string Apply()
    {
        if (!HasEdits) return _text;
        var result = new StringBuilder(_text.Length);
        int start = 0;
        foreach (var edit in Edits())
        {
            result.Append(_text, start, edit.Index - start).Append(edit.Text);
            start = edit.End;
        }
        return result.Append(_text, start, _text.Length - start).ToString();
    }
}
#pragma warning restore SUPEREXP001
