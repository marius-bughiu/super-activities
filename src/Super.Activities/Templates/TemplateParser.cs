namespace Super.Activities;

/// <summary>Parses a template with all files that it includes and collects every problem.</summary>
internal sealed class TemplateParser(TemplateFiles? files)
{
    internal const int MaxLength = 1_000_000;
    internal const int MaxDepth = 32;
    internal const int MaxIncludeDepth = 10;
    internal const int MaxErrors = 50;
    internal const int MaxFormatLength = 100;
    internal static readonly string TooLong = FormattableString.Invariant($"The template has more than {MaxLength:N0} characters. All included files count too.");

    private readonly Dictionary<string, (IReadOnlyList<TemplateNode> Nodes, int Height)> _parsed = new(StringComparer.Ordinal);
    private readonly List<string> _open = [];
    // Levels of files below the current one.
    private int _height;
    // Characters of all files. Otherwise a short template could load any number of long files.
    private int _length;
    internal List<TemplateError> Errors { get; } = [];

    internal IReadOnlyList<TemplateNode> ParseText(string text) => Parse(text, null);

    /// <summary>Parses a file of the project. A path that does not lead to one is a problem at the start of the file.</summary>
    internal IReadOnlyList<TemplateNode> ParseFile(string path)
    {
        var file = files!.Locate(path, out var mistake);
        return Load(file, mistake, new(null, 1, 1));
    }

    private IReadOnlyList<TemplateNode> Load(string? file, string? mistake, TemplatePlace at)
    {
        if (file != null)
        {
            var known = _parsed.TryGetValue(file, out var parsed);
            if (_open.Contains(file)) mistake = $"{ValueText.Describe(file)} includes itself.";
            // A known file can be deeper here than where it was included first.
            else if (_open.Count + parsed.Height > MaxIncludeDepth) mistake = $"Files are included more than {MaxIncludeDepth} levels deep.";
            else if (known) return Include(parsed.Nodes, parsed.Height);
            // The first file above the limit is reported, so do not read more of them.
            else if (_length > MaxLength) return [];
            else if (files!.Read(file, out mistake) is { } text)
            {
                var above = _height;
                _height = 0;
                _open.Add(file);
                var nodes = Parse(text, file);
                _open.RemoveAt(_open.Count - 1);
                _parsed[file] = (nodes, _height);
                return Include(nodes, _height, above);
            }
        }
        Errors.Add(at.Error(mistake!));
        return [];
    }

    private IReadOnlyList<TemplateNode> Include(IReadOnlyList<TemplateNode> nodes, int height, int? others = null)
    {
        _height = Math.Max(others ?? _height, height + 1);
        return nodes;
    }

    private IReadOnlyList<TemplateNode> Parse(string text, string? file)
    {
        // Git and editors change the line ends of a file, but the result must stay the same.
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        _length += text.Length;
        if (_length <= MaxLength) return new Source(this, text, file).Read();
        Errors.Add(new(file, 1, 1, TooLong));
        return [];
    }

    private sealed class Block(string word, TemplatePlace start, TemplatePath? list)
    {
        internal string Word => word;
        internal TemplatePlace At => start;
        // The place and condition of the part that is open.
        internal (TemplatePlace At, TemplatePath? Path) Branch { get; set; } = (start, list);
        internal List<TemplateBranch> Branches { get; } = [];
        internal IReadOnlyList<TemplateNode>? Items { get; set; }
        internal bool HasElse { get; set; }
        internal List<TemplateNode> Nodes { get; set; } = [];

        // Ends the part before {{else}} or {{/if}}.
        internal void EndBranch()
        {
            if (HasElse) return;
            if (word == "each") Items = Nodes;
            else if (Branch.Path is { } path) Branches.Add(new(Branch.At, path, word == "unless" && Branches.Count == 0, Nodes));
            Nodes = [];
        }

        internal TemplateNode? Close()
        {
            EndBranch();
            return word != "each" ? new ChoiceNode(start, Branches, Nodes) : list is null ? null : new EachNode(start, list, Items!, Nodes);
        }
    }

    private sealed class Source(TemplateParser parser, string text, string? file)
    {
        private readonly Stack<Block> _blocks = new();
        private readonly List<TemplateNode> _root = [];
        private int _line = 1;
        private int _lineStart;
        private int _counted;

        private List<TemplateNode> Nodes => _blocks.TryPeek(out var block) ? block.Nodes : _root;

        internal IReadOnlyList<TemplateNode> Read()
        {
            var position = 0;
            while (parser.Errors.Count < MaxErrors && text.IndexOf("{{", position, StringComparison.Ordinal) is >= 0 and var start)
            {
                var (before, at) = (Place(position), Place(start));
                var (content, raw, next) = Tag(start);
                if (content == null)
                {
                    Text(before, position, start);
                    Fail(at, "The tag is not closed.");
                    position = next;
                    continue;
                }
                var writesNothing = !raw && (content is ['!' or '#' or '/' or '>', ..] || content.Split(default(char[]), 2)[0] == "else");
                var (from, to) = writesNothing ? WholeLine(start, next) : (start, next);
                Text(before, position, from);
                position = to;
                if (raw) Value(at, content, raw);
                else Apply(at, content);
                if (_blocks.Count <= MaxDepth) continue;
                Fail(at, $"Blocks are nested more than {MaxDepth} levels deep.");
                return _root;
            }
            Text(Place(position), position, text.Length);
            foreach (var block in _blocks.Reverse()) Fail(block.At, $"{{{{#{block.Word}}}}} is never closed. Add {{{{/{block.Word}}}}}.");
            return _root;
        }

        // The trimmed content of a tag and the position after it. A raw tag has three braces.
        private (string? Content, bool Raw, int Next) Tag(int start)
        {
            int from = start + 2;
            if (string.CompareOrdinal(text, from, "!--", 0, 3) == 0) return Until("--}}", from + 3, "!");
            if (string.CompareOrdinal(text, from, "!", 0, 1) == 0) return Until("}}", from + 1, "!");
            var end = "}}";
            if (from < text.Length && text[from] == '{')
            {
                end = "}}}";
                from++;
            }
            var close = text.IndexOf(end, from, StringComparison.Ordinal);
            // A text such as {{"{{"}} can contain braces.
            var quote = from;
            while (quote < text.Length && char.IsWhiteSpace(text[quote])) quote++;
            if (quote < text.Length && text[quote] == '"' && text.IndexOf('"', quote + 1) is > 0 and var closing)
                close = text.IndexOf(end, closing, StringComparison.Ordinal);
            else if (text.IndexOf("{{", from, StringComparison.Ordinal) is >= 0 and var other && (close < 0 || other < close)) return (null, false, other);
            return close < 0 ? (null, false, text.Length) : (text[from..close].Trim(), end.Length == 3, close + end.Length);
        }

        private (string? Content, bool Raw, int Next) Until(string end, int from, string content) =>
            text.IndexOf(end, from, StringComparison.Ordinal) is >= 0 and var close ? (content, false, close + end.Length) : (null, false, text.Length);

        // A block, comment or include that is alone in its line leaves no empty line behind.
        private (int From, int To) WholeLine(int start, int next)
        {
            int from = start, to = next;
            while (from > 0 && text[from - 1] is ' ' or '\t') from--;
            while (to < text.Length && text[to] is ' ' or '\t') to++;
            return (from == 0 || text[from - 1] == '\n') && (to == text.Length || text[to] == '\n') ? (from, Math.Min(to + 1, text.Length)) : (start, next);
        }

        private void Apply(TemplatePlace at, string content)
        {
            if (content == "!") return;
            var parts = content.Split(default(char[]), 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var (word, rest) = (parts.FirstOrDefault() ?? "", parts.Length > 1 ? parts[1] : "");
            if (word is ['#', ..]) Open(at, word[1..], rest);
            else if (word == "else") Else(at, rest);
            else if (word is ['/', ..]) Close(at, content[1..].Trim());
            else if (word is ['>', ..]) Include(at, content[1..].Trim());
            else Value(at, content, raw: false);
        }

        private void Open(TemplatePlace at, string word, string expression)
        {
            if (word is not ("each" or "if" or "unless"))
                Fail(at, $"{ValueText.Describe("#" + word)} is not known. Use #each, #if or #unless.");
            _blocks.Push(new(word, at, word is "each" or "if" or "unless" ? Name(at, expression) : null));
        }

        private void Else(TemplatePlace at, string condition)
        {
            if (!_blocks.TryPeek(out var block) || block.HasElse)
            {
                Fail(at, block is null ? "{{else}} is outside of a block." : "{{else}} can only be the last part of a block.");
                return;
            }
            block.EndBranch();
            if (condition.Length == 0)
            {
                block.HasElse = true;
                return;
            }
            var parts = condition.Split(default(char[]), 2, StringSplitOptions.TrimEntries);
            if (block.Word == "each" || parts[0] != "if") Fail(at, "Use {{else}}, or {{else if Name}} in an #if block.");
            block.Branch = (at, Name(at, parts.Length > 1 ? parts[1] : ""));
        }

        private void Close(TemplatePlace at, string word)
        {
            if (!_blocks.Any(block => block.Word == word))
            {
                Fail(at, $"{ValueText.Describe("/" + word)} closes no open block.");
                return;
            }
            while (_blocks.Pop() is var block)
            {
                if (block.Close() is { } node) Nodes.Add(node);
                if (block.Word == word) return;
                Fail(block.At, $"{{{{#{block.Word}}}}} is not closed before {{{{/{word}}}}} in line {at.Line}.");
            }
        }

        private void Include(TemplatePlace at, string path)
        {
            if (path is ['"', _, .., '"']) path = path[1..^1];
            if (file == null)
            {
                Fail(at, "Only a template file can include another file. Use Render Template File.");
                return;
            }
            var target = TemplateFiles.Resolve(file, path, out var mistake);
            Nodes.Add(new IncludeNode(at, parser.Load(target, mistake, at)));
        }

        private void Value(TemplatePlace at, string content, bool raw)
        {
            if (content is ['"', .., '"'] && content.IndexOf('"', 1) == content.Length - 1 && content.Length > 1)
            {
                Nodes.Add(new TextNode(at, content[1..^1], Encoded: !raw));
                return;
            }
            if (TemplatePath.Read(content) is not var (path, rest) || rest is not ([] or [':', ..]))
            {
                Fail(at, content.Length == 0 ? "The tag is empty." : $"{ValueText.Describe(content)} {TemplatePath.Mistake}");
                return;
            }
            var format = rest.Length == 0 ? null : rest[1..].Trim();
            if (format is "" or { Length: > MaxFormatLength }) Fail(at, $"The format after the colon must have 1 to {MaxFormatLength} characters.");
            // .NET would write up to a billion digits.
            else if (format is { Length: > 3 } && char.IsLetter(format[0]) && format.Skip(1).All(char.IsDigit)) Fail(at, "The format can ask for at most 99 digits.");
            else Nodes.Add(new ValueNode(at, path, format, raw));
        }

        private TemplatePath? Name(TemplatePlace at, string expression)
        {
            if (TemplatePath.Read(expression) is var (path, rest) && rest.Length == 0) return path;
            Fail(at, expression.Length == 0 ? "The block needs a name, such as {{#each Rows}}." : $"{ValueText.Describe(expression)} {TemplatePath.Mistake}");
            return null;
        }

        private void Text(TemplatePlace at, int from, int to)
        {
            if (to > from) Nodes.Add(new TextNode(at, text[from..to]));
        }

        private void Fail(TemplatePlace at, string message) => parser.Errors.Add(at.Error(message));

        // Counts the lines once, so each position must be behind the last one.
        private TemplatePlace Place(int start)
        {
            for (; _counted < start; _counted++)
            {
                if (text[_counted] == '\n') (_line, _lineStart) = (_line + 1, _counted + 1);
            }
            return new(file, _line, start - _lineStart + 1);
        }
    }
}
