using System.Text;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Governance.Activities;

// Reads { user: robot, password: Tulip } and [a, b] in YAML, { user = "robot" } in TOML and JSON on one line. Each pair
// gets an entry of its own, and the name in front of a list names its values. Scripts and templates have brackets too,
// so nothing here is an error. A bracket or quotation mark without an end only changes which text belongs together.
internal sealed class CollectionReader
{
    // The text in front of the first bracket. YAML allows tags and anchors there.
    private static readonly Regex Start = new(
        @"\A(?<indent>(?>\s*))(?<lead>(?>(?:-\s+)*)(?>(?:export\s+)?)(?:" +
        @"(?:""(?<name>(?:[^""\\]|\\.){1,64})""|'(?<name>(?:[^']|''){1,64})'|(?<name>[\w.-]{1,64}))(?>\s*)[:=]|(?<name>[\w.-][\w .-]{0,63}):)?)" +
        @"(?>\s*)(?>(?:[!&]\S*\s+)*)(?=[\[{])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly string[] _lines;
    private readonly int _indent;
    private readonly SecretScanner _names;
    private readonly IReadOnlyDictionary<string, string>? _anchors;
    private readonly List<FileEntry> _entries;
    private readonly Stack<(bool List, string? Name)> _outer = new();
    // The collection around the current position. A list hands its name to its values.
    private (bool List, string? Name) _inside;
    // The name of a pair whose value comes next.
    private string? _key;
    private string _quotes = "\"'";
    private int _line, _at;

    private CollectionReader(string[] lines, int line, Match start, string? name, SecretScanner names,
        IReadOnlyDictionary<string, string>? anchors, List<FileEntry> entries)
    {
        (_lines, _line, _at, _names, _anchors, _entries) = (lines, line, start.Length, names, anchors, entries);
        _inside = (false, start.Groups["name"] is { Success: true } own ? own.Value.Trim() : name);
        // Without anything in front of the bracket, the next lines can start in the same column.
        _indent = start.Groups["indent"].Length - (start.Groups["lead"].Length == 0 ? 1 : 0);
    }

    private string Line => _lines[_line];

    // Reads the collection that starts on a line and moves to its last line. Returns false if none starts there. anchors has
    // the values that *name stands for and is null in a format other than YAML. name is the key on a line above.
    internal static bool Read(string[] lines, ref int index, SecretScanner names, IReadOnlyDictionary<string, string>? anchors,
        List<FileEntry> entries, string? name = null)
    {
        if (Start.Match(lines[index]) is not { Success: true } start)
            return false;
        var reader = new CollectionReader(lines, index, start, name, names, anchors, entries);
        do
            while (reader._at < reader.Line.Length)
                reader.ReadNext();
        while (reader._outer.Count > 0 && reader.MoveDown());
        index = reader._line;
        return true;
    }

    // The next line belongs to the collection if it is indented further than the first one. The closing bracket can be
    // level with it, and a comment can stand anywhere. A private key has its own lines and is read by the caller.
    private bool MoveDown()
    {
        for (int next = _line + 1; next < _lines.Length; next++)
        {
            string line = _lines[next];
            int indent = Indent(line);
            if (indent == line.Length)
                continue;
            if (indent <= _indent && line[indent] != '#' && (indent < _indent || line[indent] is not ('}' or ']'))
                || line.Contains("-----BEGIN ", StringComparison.Ordinal))
                return false;
            (_line, _at) = (next, indent);
            return true;
        }
        return false;
    }

    private void ReadNext()
    {
        char c = Line[_at];
        if (IsComment(Line, _at))
        {
            Add(null, Line[_at..].TrimEnd());
            _at = Line.Length;
        }
        else if (char.IsWhiteSpace(c))
            _at++;
        else if (c == ',' || IsBracket(c))
        {
            if (c is '{' or '[')
            {
                _outer.Push(_inside);
                _inside = (c == '[', c == '[' ? _key ?? _inside.Name : null);
            }
            else if (c != ',' && _outer.TryPop(out var around))
                _inside = around;
            _key = null;
            _at++;
        }
        else if (_quotes.Contains(c) && ReadQuoted() is { } text)
        {
            int next = _at;
            while (next < Line.Length && char.IsWhiteSpace(Line[next]))
                next++;
            if (_key is null && next < Line.Length && Line[next] is ':' or '=')
                (_key, _at) = (text, next + 1);
            else
                AddValue(text);
        }
        else if (c is not ('!' or '&') || !SkipProperties())
            ReadPlain();
    }

    // The text between two quotation marks, or null if the second one is missing. Then the first one is part of the text.
    private string? ReadQuoted()
    {
        (int line, int at) = (_line, _at);
        char quote = Line[_at++];
        var text = new StringBuilder();
        while (true)
        {
            int end = QuoteEnd(Line, quote, _at);
            text.Append(Line, _at, (end < 0 ? Line.Length : end - 1) - _at);
            if (end >= 0)
            {
                _at = end;
                return text.ToString();
            }
            text.Append('\n');
            if (MoveDown())
                continue;
            // Nobody looks for the end again, so a file full of these does not take longer.
            _quotes = _quotes.Replace(quote.ToString(), "", StringComparison.Ordinal);
            (_line, _at) = (line, at);
            return null;
        }
    }

    // &label and !!str say nothing about a quoted text or a collection. In front of other text they stay, as in !secret orders.
    private bool SkipProperties()
    {
        string line = Line;
        int at = _at;
        while (at < line.Length && line[at] is '!' or '&')
        {
            while (at < line.Length && !char.IsWhiteSpace(line[at]) && line[at] != ',' && !IsBracket(line[at]))
                at++;
            while (at < line.Length && char.IsWhiteSpace(line[at]))
                at++;
        }
        if (at == line.Length || line[at] is not ('"' or '\'' or '{' or '['))
            return false;
        _at = at;
        return true;
    }

    // Text without quotation marks, up to the next sign of the collection.
    private void ReadPlain()
    {
        string line = Line;
        int start = _at;
        bool named = _key is not null;
        for (; _at < line.Length && line[_at] != ',' && !IsBracket(line[_at]) && !IsComment(line, _at); _at++)
        {
            // A list holds values such as C:\Data or a=b, so a pair in it needs ": ".
            if (named || line[_at] is not (':' or '=')
                || _inside.List && (line[_at] == '=' || _at + 1 < line.Length && !char.IsWhiteSpace(line[_at + 1])))
                continue;
            named = true;
            string name = line[start.._at].TrimEnd();
            if (IsName(name) && !IsAddress(line, _at, name, _names))
            {
                _key = name;
                _at++;
                return;
            }
        }
        string text = line[start.._at].TrimEnd();
        if (_at < line.Length && line[_at] is '{' or '[')
        {
            // ${PASSWORD} and settings[0] stand for a value, so the name says nothing about this text.
            _key = null;
            Add(null, text);
        }
        else
            AddValue(Resolve(text, _anchors).Trim('"', '\''));
    }

    private void AddValue(string text)
    {
        Add(_key ?? _inside.Name, text);
        _key = null;
    }

    private void Add(string? name, string text)
    {
        if (text.Length > 0)
            _entries.Add(new(name ?? $"line {_line + 1}", name, text));
    }

    private static bool IsBracket(char c) => c is '{' or '}' or '[' or ']';

    private static bool IsComment(string line, int at) => line[at] == '#' && (at == 0 || char.IsWhiteSpace(line[at - 1]));

    private static bool IsName(string text) =>
        text.Length is > 0 and <= 64 && text.All(static c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ');

    internal static int Indent(string line) => line.Length - line.AsSpan().TrimStart().Length;

    // Whether the colon belongs to https://... and is no separator. password://Tulip is a pair in a .properties file.
    internal static bool IsAddress(string line, int colon, string name, SecretScanner names) =>
        string.CompareOrdinal(line, colon, "://", 0, 3) == 0 && !names.IsCredentialName(name);

    // *name stands for another value in YAML. If that is not a text on one line, nothing is left, because the name is no credential.
    internal static string Resolve(string text, IReadOnlyDictionary<string, string>? anchors) =>
        anchors is null || text.Length < 2 || text[0] != '*' || text.Any(char.IsWhiteSpace) ? text : anchors.GetValueOrDefault(text[1..], "");

    // Position behind the closing quotation mark, or -1. A backslash escapes the next character in "...", and ''
    // is an apostrophe in '...'.
    internal static int QuoteEnd(string text, char quote, int from)
    {
        for (int i = from; i < text.Length; i++)
            if (quote == '"' && text[i] == '\\' || quote == '\'' && text[i] == quote && i + 1 < text.Length && text[i + 1] == quote)
                i++;
            else if (text[i] == quote)
                return i + 1;
        return -1;
    }
}
