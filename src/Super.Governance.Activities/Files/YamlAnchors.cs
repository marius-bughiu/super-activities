namespace Super.Governance.Activities;

// Knows which text *orders stands for while a YAML file is read from top to bottom. &orders only counts where a value starts.
// In a comment, a quoted text or a script behind "|" the same characters are text.
internal sealed class YamlAnchors
{
    private readonly Dictionary<string, string> _document = new(StringComparer.Ordinal);
    private Dictionary<string, string> _current;
    // The column of the last name or "-" with a value on its own line, or -1. A line further to the right belongs to this value.
    private int _column = -1;

    internal YamlAnchors() => _current = _document;

    internal void Set(string name, string text) => _current[name] = text;

    // If the anchor is unknown or does not stand in front of a text, nothing is left, because its name is no credential.
    internal string Resolve(string text) =>
        text.Length < 2 || text[0] != '*' || text.Any(char.IsWhiteSpace) ? text : _current.GetValueOrDefault(text[1..], "");

    // Reads the anchor on the next line.
    internal void MoveTo(string line)
    {
        int column = CollectionReader.Indent(line);
        if (column == line.Length || line[column] == '#')
            return;
        if (line.StartsWith("---", StringComparison.Ordinal) && (line.Length == 3 || char.IsWhiteSpace(line[3])))
        {
            _document.Clear();
            (_current, _column) = (_document, -1);
            return;
        }
        if (_column < 0 || column <= _column)
        {
            _current = _document;
            _column = ReadNode(line, column);
            return;
        }
        // The text can be a YAML file of its own.
        if (_current == _document)
            _current = new(StringComparer.Ordinal);
        ReadNode(line, column);
    }

    // Reads "- name: &orders text". Returns the column of the name, or of the last "-", if a value follows on the line. Otherwise
    // the lines below hold the value and the result is -1.
    private int ReadNode(string line, int at)
    {
        int column = at;
        while (at < line.Length && line[at] == '-' && (at + 1 == line.Length || char.IsWhiteSpace(line[at + 1])))
            (column, at) = (at, SkipSpaces(line, at + 1));
        if (NameEnd(line, at) is >= 0 and var end)
        {
            // In front of a name the anchor stands for the name.
            int name = SkipProperties(line, at, out string? ofName);
            if (ofName is not null)
                Set(ofName, line[name..(end - 1)].Trim().Trim('"', '\''));
            (column, at) = (at, SkipSpaces(line, end));
        }
        string value = line[SkipProperties(line, at, out string? anchor)..];
        if (ConfigurationText.Comment(value) is >= 0 and var comment)
            value = value[..comment];
        value = value.TrimEnd();
        if (anchor is not null)
            Set(anchor, value.Length > 0 && value[0] is '{' or '[' or '|' or '>' ? "" : value.Trim('"', '\''));
        return value.Length > 0 ? column : -1;
    }

    // Position behind "name:", or -1. The colon needs a space, so https://... is no name.
    private static int NameEnd(string line, int at)
    {
        at = SkipProperties(line, at, out _);
        if (at == line.Length || line[at] is '{' or '[')
            return -1;
        if (line[at] is '"' or '\'')
        {
            int end = CollectionReader.QuoteEnd(line, line[at], at + 1);
            return end >= 0 && IsColon(line, end = SkipSpaces(line, end)) ? end + 1 : -1;
        }
        for (; at < line.Length && !(line[at] == '#' && char.IsWhiteSpace(line[at - 1])); at++)
            if (IsColon(line, at))
                return at + 1;
        return -1;
    }

    private static bool IsColon(string line, int at) =>
        at < line.Length && line[at] == ':' && (at + 1 == line.Length || char.IsWhiteSpace(line[at + 1]));

    // Position behind anchors and tags such as &orders and !!str. In front of a text without quotation marks a tag stays,
    // because !secret orders is no password.
    internal static int SkipProperties(string line, int at, out string? anchor)
    {
        anchor = null;
        int tag = -1;
        while (at + 1 < line.Length && (line[at] == '!' || line[at] == '&' && IsAnchor(line[at + 1])))
        {
            int start = at;
            // The name in !<tag:yaml.org,2002:str> can have a comma.
            bool pointed = line[at + 1] == '<';
            do
                at++;
            while (at < line.Length && (pointed ? line[at - 1] != '>' && !char.IsWhiteSpace(line[at]) : IsAnchor(line[at])));
            if (line[start] == '&')
                anchor = line[(start + 1)..at];
            else if (tag < 0)
                tag = start;
            at = SkipSpaces(line, at);
        }
        return tag < 0 || at == line.Length || line[at] is '"' or '\'' or '#' or ',' || CollectionReader.IsBracket(line[at]) ? at : tag;
    }

    private static bool IsAnchor(char c) => !char.IsWhiteSpace(c) && c != ',' && !CollectionReader.IsBracket(c);

    private static int SkipSpaces(string line, int at)
    {
        while (at < line.Length && char.IsWhiteSpace(line[at]))
            at++;
        return at;
    }
}
