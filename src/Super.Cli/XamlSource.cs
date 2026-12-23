using System.Xml;
using System.Xml.Linq;

namespace Super.Cli;

// XML identifies the elements. Apply edits to their original source ranges to
// retain namespace spelling, expressions, comments, whitespace and designer XML.
internal sealed class XamlSource
{
    private const int MaxCharacters = 16 * 1024 * 1024;
    private readonly List<int> _lines = [];
    internal string Text { get; }
    internal XElement Root { get; }
    internal string NewLine { get; }

    private sealed class Tag(int start, string name)
    {
        internal int Start => start;
        internal string Name => name;
        internal int Close;
        internal int End;
    }

    internal XamlSource(string text)
    {
        if (text.Length > MaxCharacters) throw TooLarge();
        Text = text;
        int first = text.StartsWith('\uFEFF') ? 1 : 0;
        _lines.Add(first);
        for (int i = first; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            _lines.Add(i + 1);
        }
        NewLine = _lines.Count < 2 ? "\n" :
            text[_lines[1] - 1] == '\r' ? "\r" :
            _lines[1] >= 2 && text[_lines[1] - 2] == '\r' ? "\r\n" : "\n";

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxCharacters
        };
        XmlReader Read() => XmlReader.Create(new StringReader(text[first..]), settings);
        // LINQ to XML exposes start positions only. Record matching end tags
        // and enforce structural limits before building the tree.
        var tags = new List<Tag>();
        var open = new Stack<Tag>();
        using (var reader = Read())
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.Depth >= 512 || tags.Count >= 100_000) throw TooLarge();
                    var tag = new Tag(Offset((IXmlLineInfo)reader) - 1, reader.Name);
                    tags.Add(tag);
                    if (!reader.IsEmptyElement) open.Push(tag);
                    else
                    {
                        tag.End = TagEnd(tag.Start);
                        tag.Close = tag.End - 2;
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    var tag = open.Pop();
                    tag.Close = Offset((IXmlLineInfo)reader) - 2;
                    tag.End = TagEnd(tag.Close);
                }
            }
        }
        using var tree = Read();
        Root = XElement.Load(tree, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        int index = 0;
        foreach (var element in Root.DescendantsAndSelf()) element.AddAnnotation(tags[index++]);
    }

    private static InvalidDataException TooLarge() => new("XAML exceeds the size or nesting limit.");
    private int Offset(IXmlLineInfo line) => _lines[line.LineNumber - 1] + line.LinePosition - 1;
    private int TagEnd(int start)
    {
        // A literal '>' is valid inside a quoted attribute.
        for (int i = start; ; i++)
        {
            if (Text[i] == '>') return i + 1;
            if (Text[i] is '\'' or '"') i = Text.IndexOf(Text[i], i + 1);
        }
    }

    private static Tag Range(XElement element) => element.Annotation<Tag>()!;

    internal static int QualifiedNameLength(XElement element) => Range(element).Name.Length;

    internal static string Qualified(XElement scope, string local)
    {
        string name = Range(scope).Name;
        return name[..(name.IndexOf(':') + 1)] + local;
    }

    internal readonly record struct Edit(int Start, int End, string Replacement);

    internal Edit Remove(XAttribute attribute)
    {
        int start = Offset((IXmlLineInfo)attribute);
        int quote = Text.IndexOfAny(['"', '\''], start);
        int end = Text.IndexOf(Text[quote], quote + 1) + 1;
        if (Text[start - 1] is ' ' or '\t') start--;
        return new(start, end, "");
    }

    internal Edit Replace(XElement element, string replacement) =>
        new(Range(element).Start, Range(element).End, replacement);

    internal Edit Wrap(XElement element, string open, string close)
    {
        var tag = Range(element);
        return Replace(element, open + Text[tag.Start..tag.End] + close);
    }

    internal Edit Insert(XElement parent, string content, XElement? before = null)
    {
        var tag = Range(parent);
        if (parent.IsEmpty) return new(tag.Close, tag.End, $">{content}</{tag.Name}>");
        int position = before == null ? tag.Close : Range(before).Start;
        int line = Text.LastIndexOfAny(['\r', '\n'], position) + 1;
        var indent = Text.AsSpan(line, position - line);
        if (line > 0 && indent.IsWhiteSpace())
        {
            if (before == null) content = (indent.Contains('\t') ? "\t" : "  ") + content;
            content += NewLine + indent.ToString();
        }
        return new(position, position, content);
    }

    internal string Apply(params Edit[] edits)
    {
        var text = Text;
        foreach (var edit in edits.OrderByDescending(e => e.Start))
            text = string.Concat(text.AsSpan(0, edit.Start), edit.Replacement, text.AsSpan(edit.End));
        return text;
    }
}
