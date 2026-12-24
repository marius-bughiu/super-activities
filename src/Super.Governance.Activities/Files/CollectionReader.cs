using System.Text;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Governance.Activities;

// How a text file is read line by line. In a Plain file, such as .ini, "#" and brackets are part of a value.
internal enum LineFormat { Plain, Common, Toml, Yaml }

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

    // name = value or [table] in TOML. A list without its last bracket ends here.
    private static readonly Regex Statement = new(
        @"\A(?>\s*)(?:(?>(?:(?:""[^""]*""|'[^']*'|[\w-]+)(?>\s*)\.?(?>\s*))+)=|\[\[?(?>\s*)(?!(?:true|false|inf|nan)\b)[A-Za-z_][\w.""' -]*\]\]?(?>\s*)(?:#.*)?\z)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly string[] _lines;
    private readonly LineFormat _format;
    private readonly int _indent;
    private readonly SecretScanner _names;
    private readonly YamlAnchors? _anchors;
    private readonly List<FileEntry> _entries;
    private readonly Stack<(bool List, string? Name)> _outer = new();
    // The collection around the current position. A list hands its name to its values.
    private (bool List, string? Name) _inside;
    // The name of a pair whose value comes next.
    private string? _key;
    // The anchor in front of the next text.
    private string? _anchor;
    private string _quotes = "\"'";
    private int _line, _at;

    private CollectionReader(string[] lines, int line, Match start, string? name, LineFormat format, SecretScanner names,
        YamlAnchors? anchors, List<FileEntry> entries)
    {
        (_lines, _line, _at, _format, _names, _anchors, _entries) = (lines, line, start.Length, format, names, anchors, entries);
        _inside = (false, start.Groups["name"] is { Success: true } own ? own.Value.Trim() : name);
        // Without anything in front of the bracket, the next lines can start in the same column.
        _indent = start.Groups["indent"].Length - (start.Groups["lead"].Length == 0 ? 1 : 0);
    }

    private string Line => _lines[_line];

    // Reads the collection that starts on a line and moves to its last line. Returns false if none starts there. anchors is
    // null in a format other than YAML. name is the key on a line above.
    internal static bool Read(string[] lines, ref int index, LineFormat format, SecretScanner names, YamlAnchors? anchors,
        List<FileEntry> entries, string? name = null)
    {
        if (Start.Match(lines[index]) is not { Success: true } start)
            return false;
        var reader = new CollectionReader(lines, index, start, name, format, names, anchors, entries);
        do
            while (reader._at < reader.Line.Length)
                reader.ReadNext();
        while (reader._outer.Count > 0 && reader.MoveDown());
        index = reader._line;
        return true;
    }

    // The next line belongs to the collection if it is indented further than the first one. The closing bracket can be
    // level with it, and a comment can stand anywhere. So can the values of a list in TOML. A private key has its own lines
    // and is read by the caller.
    private bool MoveDown()
    {
        for (int next = _line + 1; next < _lines.Length; next++)
        {
            string line = _lines[next];
            int indent = Indent(line);
            if (indent == line.Length)
                continue;
            bool inside = indent > _indent || line[indent] == '#' || indent == _indent && line[indent] is '}' or ']'
                || _format == LineFormat.Toml && _inside.List && !Statement.IsMatch(line);
            if (!inside || line.Contains("-----BEGIN ", StringComparison.Ordinal))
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
            SetAnchor("");
            _key = null;
            _at++;
        }
        else if (_quotes.Contains(c) && ReadQuoted() is { } text)
        {
            SetAnchor(text);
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
        if (_format == LineFormat.Toml && ReadLongText(_lines, ref _line, ref _at) is { } whole)
            return whole;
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

    // Reads the text between two times three quotation marks in TOML and moves behind it. Returns null for any other text.
    internal static string? ReadLongText(string[] lines, ref int line, ref int at)
    {
        string first = lines[line];
        if (string.CompareOrdinal(first, at, "\"\"\"", 0, 3) != 0 && string.CompareOrdinal(first, at, "'''", 0, 3) != 0)
            return null;
        var text = new StringBuilder();
        for (int row = line, from = at + 3; row < lines.Length; row++, from = 0)
        {
            string part = lines[row], quotes = first.Substring(at, 3);
            int end = from;
            while (end < part.Length && string.CompareOrdinal(part, end, quotes, 0, 3) != 0)
                end += part[end] == '\\' && quotes[0] == '"' ? 2 : 1;
            if (end >= part.Length)
            {
                text.Append(part, from, part.Length - from).Append('\n');
                continue;
            }
            // Up to two more quotation marks belong to the text.
            while (end + 3 < part.Length && part[end + 3] == quotes[0])
                end++;
            text.Append(part, from, end - from);
            (line, at) = (row, end + 3);
            return text.ToString().Trim();
        }
        return null;
    }

    // &orders and !!str are no part of a value. Outside YAML they can only stand in front of a quoted text or a bracket.
    private bool SkipProperties()
    {
        int at = YamlAnchors.SkipProperties(Line, _at, out string? anchor);
        if (at == _at || _anchors is null && (at == Line.Length || Line[at] is not ('"' or '\'' or '{' or '[')))
            return false;
        _at = at;
        _anchor = anchor ?? _anchor;
        return true;
    }

    private void SetAnchor(string text)
    {
        if (_anchor is not null)
            _anchors?.Set(_anchor, text);
        _anchor = null;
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
                SetAnchor(name);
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
            return;
        }
        text = (_anchors?.Resolve(text) ?? text).Trim('"', '\'');
        SetAnchor(text);
        AddValue(text);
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

    internal static bool IsBracket(char c) => c is '{' or '}' or '[' or ']';

    private static bool IsComment(string line, int at) => line[at] == '#' && (at == 0 || char.IsWhiteSpace(line[at - 1]));

    private static bool IsName(string text) =>
        text.Length is > 0 and <= 64 && text.All(static c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ');

    internal static int Indent(string line) => line.Length - line.AsSpan().TrimStart().Length;

    // Whether the colon belongs to https://... and is no separator. password://Tulip is a pair in a .properties file.
    internal static bool IsAddress(string line, int colon, string name, SecretScanner names) =>
        string.CompareOrdinal(line, colon, "://", 0, 3) == 0 && !names.IsCredentialName(name);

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
