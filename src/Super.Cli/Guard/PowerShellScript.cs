using System.Text;
using System.Text.RegularExpressions;

namespace Super.Cli.Guard;

/// <summary>
/// Reads the common part of Windows PowerShell and PowerShell 7. Words, quotes and comments end where the tokenizer of
/// PowerShell ends them. A command, such as Write-Host a#b, follows other rules than an expression, such as $x.Name + 1.
/// </summary>
internal sealed partial class PowerShellScript(string text, int depth) : ShellScript(Prepare(text), depth)
{
    private const char End = '\uffff';
    private const string NotClosed = "a quote or bracket is not closed";
    private const string Unclear = "it is unclear where a command starts";
    // Statements with a block in braces. The next one can follow the last brace directly.
    private static readonly HashSet<string> Blocks =
    [
        "if", "elseif", "else", "while", "until", "do", "for", "foreach", "switch", "try", "catch", "finally", "trap", "function",
        "filter", "data", "class", "enum", "param", "begin", "process", "end", "clean", "dynamicparam", "default"
    ];
    // These have a name, a type or a value in front of the block.
    private static readonly HashSet<string> Named = ["switch", "catch", "trap", "function", "filter", "data", "class", "enum"];
    // The next brace holds the entries of a hash table.
    private bool _table;
    // The next word is the value of an option, as in -Name: value.
    private bool _valueFollows;

    // Every line end means the same.
    private static string Prepare(string text)
    {
        if (text.AsSpan().IndexOfAny(Hole, End) >= 0) throw new UnreadableCommandException("it holds a character that is not text");
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    protected override void ReadList(char? close)
    {
        // A name and = stand in front of each value of a hash table.
        bool table = _table, key = _table;
        _table = false;
        var command = Reading = new();
        bool called = false;
        // A pipe can end a line or start the next one.
        bool piped = false;
        PipeStage? before = null;
        // The statement with a block that the reader works on, and whether its condition ends it.
        string? block = null;
        bool ends = false;
        // The last such statement, for else, catch and the condition of do.
        (string? Name, PipeStage? Stage) last = default;
        void Finish()
        {
            if (called && command.Words.Count == 0) throw new UnreadableCommandException("it calls nothing");
            if (!command.IsEmpty)
            {
                Add(command);
                Stage.Pipeline.Assigned |= command.Words.Any(KeepsOutput().IsMatch) ||
                    command.Words is [var name, ..] && name.ToLowerInvariant() is "set" or "function" or "filter";
                (piped, before) = (false, null);
            }
            (command, called, block, ends) = (Reading = new(), false, null, false);
            _valueFollows = false;
        }

        while (true)
        {
            SkipBlanks();
            char c = Current;
            bool first = command.Words.Count == 0;
            if (AtEnd)
            {
                if (close != null) throw new UnreadableCommandException(NotClosed);
                Finish();
                return;
            }
            else if (c == close)
            {
                Finish();
                Position++;
                return;
            }
            else if (c is ')' or '}') throw new UnreadableCommandException("a bracket is not balanced");
            else if (c == '\n' && block != null) Position++;
            else if (c == '&' && Peek(1) != '&' && first)
            {
                called = true;
                Position++;
            }
            else if (c is ';' or '\n' or '|' or '&')
            {
                Finish();
                bool twice = c is '|' or '&' && Peek(1) == c;
                if (c == '|' && !twice)
                {
                    Stage = before ?? Stage;
                    NextStage();
                    (piped, before) = (true, null);
                }
                else if (!piped || c != '\n')
                {
                    before = c == '\n' ? before ?? Stage : null;
                    NextPipeline();
                }
                key = table;
                Position += twice ? 2 : 1;
            }
            else if (AtRedirect())
            {
                // PowerShell would look for a program with this name.
                if (first) throw new UnreadableCommandException(Unclear);
                ReadRedirect(command);
            }
            else if (command.Expression || first && !called && (key || StartsExpression()))
            {
                command.Expression = true;
                if (c == '=' && !first)
                {
                    // Behind it comes a statement of its own.
                    Position++;
                    Finish();
                    Stage.Pipeline.Assigned |= !key;
                    key = false;
                    SkipBlanks(lines: true);
                }
                else if (char.IsLetter(c) && !(key && first))
                {
                    // foreach ($x in ..) and [CmdletBinding()] param(..)
                    int start = Position;
                    string name = ReadName();
                    if (name.ToLowerInvariant() is not ("in" or "param" or "class" or "enum")) throw new UnreadableCommandException(Unclear);
                    if (!name.Equals("in", StringComparison.OrdinalIgnoreCase)) Position = start;
                    Finish();
                }
                else
                {
                    var word = new StringBuilder();
                    // The next clause of a switch can follow its block directly.
                    bool clause = c == '{' && !first;
                    if (clause) ReadValue(word, expression: true);
                    else ReadOperand(word);
                    command.Words.Add(word.ToString());
                    if (clause) Finish();
                }
            }
            else if (block != null)
            {
                if (c is not ('(' or '{'))
                {
                    int start = Position;
                    command.Words.Add(ReadArgument());
                    // A comment can touch some names.
                    if (c != '-' && !Named.Contains(block) || Source.AsSpan(start, Position - start).IndexOfAny('#', '<', '>') >= 0) throw new UnreadableCommandException(Unclear);
                    continue;
                }
                var word = new StringBuilder();
                ReadValue(word, expression: false);
                command.Words.Add(word.ToString());
                if (c == '(' && !ends) continue;
                last = (block, Stage);
                Finish();
            }
            else if (first)
            {
                var word = new StringBuilder();
                int start = Position;
                ReadWord(word);
                command.Words.Add(word.ToString());
                // The words behind a pipe or & are names of commands.
                if (called || Stage.Index > 0) continue;
                string name = Source[start..Position].ToLowerInvariant();
                command.Condition = name is "if" or "elseif" or "while";
                if (Blocks.Contains(name))
                {
                    bool loop = last.Name == "do" && name is "while" or "until";
                    if (loop || name is "elseif" or "else" or "catch" or "finally") Stage = last.Stage ?? Stage;
                    (block, ends) = (name, loop || name == "param");
                }
                // Behind these comes a statement of its own.
                else if (name is "return" or "throw" or "exit") Finish();
            }
            else command.Words.Add(ReadArgument());
        }
    }

    // The parameters OutVariable, PipelineVariable and the ones for the other streams of every cmdlet, and Variable of Tee-Object.
    // The command set is Set-Variable, and any later command can call a function.
    [GeneratedRegex(@"(?i)\A-(?:[eiopw]v|(?:error|information|out|warning)v[a-z]*|pi[a-z]*|va[a-z]*)(?::|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex KeepsOutput();
    [GeneratedRegex(@"\G-(?:not|bnot|[ci]?split|join)(?![a-z])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Sign();
    // An operator can follow a number directly.
    [GeneratedRegex(@"\G(?:0x[0-9a-f]+|(?:[0-9]+(?:\.(?!\.)[0-9]*)?|\.[0-9]+)(?:e[+-]?[0-9]+)?)(?:u?[lsy]|[und])?(?:[kmgtp]b)?(?![^\s&(),;{|}!#%*+./<=>\]-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Number();
    // The name of a program can start with a digit, as in 7z.
    [GeneratedRegex(@"\G[\w./\\:@+%=~^-]+(?![^\s&(),;{|}])", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    private static bool IsBlank(char c) => c is ' ' or '\t' or '\f' or '\v' or '\u0085' || c > '\u007f' && char.IsSeparator(c);
    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool EndsWord(char c) => c is End or '\n' or '&' or '(' or ')' or ',' or ';' or '{' or '|' or '}' || IsBlank(c);
    private bool AtRedirect() => Current is '<' or '>' || Peek(1) == '>' && Current is '*' or >= '1' and <= '6';

    // Dashes and quotes that a text program put in place of the plain ones. PowerShell accepts them.
    private static void RefuseTypographic(char c)
    {
        if (c is >= '\u2013' and <= '\u2015' or >= '\u2018' and <= '\u201e') throw new UnreadableCommandException("it uses typographic quotes or dashes");
    }

    // White space, comments and escaped line ends in front of the next word.
    private void SkipBlanks(bool lines = false)
    {
        while (!AtEnd)
        {
            if (IsBlank(Current) || lines && Current == '\n') Position++;
            else if (Current == '`' && (Peek(1) == '\n' || IsBlank(Peek(1)))) Position += 2;
            else if (Current == '#') SkipLine();
            else if (At("<#")) SkipComment();
            else return;
        }
    }

    // The first end counts. Comments do not nest.
    private void SkipComment()
    {
        int end = Source.IndexOf("#>", Position + 2, StringComparison.Ordinal);
        if (end < 0) throw new UnreadableCommandException("a comment is not closed");
        Position = end + 2;
    }

    // Whether a statement starts with a value, or with an operator in front of one.
    private bool StartsExpression()
    {
        char c = Current, next = Peek(1);
        if (char.IsAsciiDigit(c))
        {
            if (Number().IsMatch(Source, Position)) return true;
            return Name().IsMatch(Source, Position) ? false : throw new UnreadableCommandException(Unclear);
        }
        return c switch
        {
            // += is no operator here, but a part of a name.
            '+' or '-' or '!' or ',' when next == '=' => throw new UnreadableCommandException(Unclear),
            '\'' or '"' or '@' or '(' or '{' or '[' or '+' or ',' => true,
            '$' => next == '(' || EndOfVariable() > 0,
            '!' => !char.IsLetter(next) && next != '_',
            '.' => char.IsAsciiDigit(next),
            // PowerShell reads no option here. Perhaps the line in front of it does not end in an escape character.
            '-' => !char.IsLetter(next) || Sign().IsMatch(Source, Position) ? true : throw new UnreadableCommandException(Unclear),
            _ => false
        };
    }

    // One argument. Commas join values to a list.
    private string ReadArgument()
    {
        var word = new StringBuilder();
        while (true)
        {
            ReadWord(word);
            SkipBlanks();
            if (Current != ',') return word.ToString();
            word.Append(Hole);
            Position++;
            SkipBlanks(lines: true);
        }
    }

    // One word of a command. A value at its start ends it, so 'a'b are two words and a'b' is one.
    private void ReadWord(StringBuilder word)
    {
        (int start, int length, bool isValue) = (Position, word.Length, _valueFollows);
        _valueFollows = false;
        if (ReadValue(word, expression: false)) ReadMembers(word, expression: false);
        // The dot in ."a b" calls a script in the current scope.
        else if (Current == ']' || Current == '.' && Peek(1) is '$' or '\'' or '"') word.Append(Source[Position++]);
        else if (Current == '-' && (char.IsLetter(Peek(1)) || Peek(1) is '_' or '?')) ReadOption(word, isValue);
        else ReadBare(word);
        if (Position == start) throw new UnreadableCommandException("a value is missing");
        if (word.Length == length + 3 && word.ToString(length, 3) == "--%") throw new UnreadableCommandException("it stops parsing with --%");
    }

    private void ReadBare(StringBuilder word)
    {
        // The label of a loop, such as :outer. In a longer word PowerShell takes the character behind it literally, also a quote.
        if (Current == ':' && (char.IsLetter(Peek(1)) || Peek(1) == '_'))
        {
            word.Append(Source[Position++]).Append(ReadName());
            RefuseTypographic(Current);
            if (Current is '\'' or '"' or '$' or '`') throw new UnreadableCommandException("a quote, variable or escape character follows a label");
        }
        while (!EndsWord(Current))
        {
            char c = Current;
            RefuseTypographic(c);
            if (c == '\'') ReadLiteral(word);
            else if (c == '"') ReadQuoted(word);
            else if (c == '`') ReadEscape(word, quoted: false);
            else if (c == '$') ReadExpansion(word, hereString: false);
            else
            {
                // A lone ? is an alias of Where-Object.
                word.Append(c == '*' || c == '?' && !(word.Length == 0 && EndsWord(Peek(1))) ? Hole : c);
                Position++;
            }
        }
    }

    // -Name or -Name:value. Only quotes have a meaning in the name.
    private void ReadOption(StringBuilder word, bool isValue)
    {
        while (!EndsWord(Current) && Current is not ('.' or '['))
        {
            char c = Current;
            RefuseTypographic(c);
            if (c is '\'' or '"')
            {
                ReadBare(word);
                return;
            }
            word.Append(c);
            Position++;
            if (c != ':') continue;
            // An option that is a value itself takes none, and behind -- no option does.
            if (isValue || Reading.Words.Contains("--")) return;
            // Behind white space or a comment the value is an argument of its own.
            int end = Position;
            SkipBlanks();
            _valueFollows = Position > end;
            if (_valueFollows) return;
            if (Current == '-' && char.IsLetter(Peek(1))) ReadOption(word, isValue: true);
            else if (!EndsWord(Current) || Current is '(' or '{') ReadWord(word);
            return;
        }
    }

    // A string, a variable or a bracket.
    private bool ReadValue(StringBuilder word, bool expression)
    {
        char c = Current, next = Peek(1);
        if (c == '\'') ReadLiteral(word);
        else if (c == '"') ReadQuoted(word);
        else if (c == '@' && next is '\'' or '"') ReadHereString(word);
        else if (c == '{')
        {
            Position++;
            ReadGroup('}');
            word.Append(Hole);
        }
        else if (c == '(' || c is '$' or '@' && next == '(' || c == '@' && next == '{')
        {
            Position += c == '(' ? 1 : 2;
            _table = next == '{' && c == '@';
            ReadNested(_table ? '}' : ')');
            word.Append(Hole);
        }
        else if (c is '$' or '@' && EndOfVariable() is > 0 and var end && (expression || IsVariable(end)))
        {
            Position = end;
            word.Append(Hole);
        }
        else return false;
        return true;
    }

    // The end of $name, ${name} or @name. Zero without a name.
    private int EndOfVariable()
    {
        int end = Position + 1;
        if (At("${"))
        {
            end = Source.IndexOf('}', end);
            if (end < 0) throw new UnreadableCommandException(NotClosed);
            if (Source.AsSpan(Position, end - Position).IndexOfAny('`', '"') >= 0) throw new UnreadableCommandException("the name of a variable holds quotes or escape characters");
            return end + 1;
        }
        if (Peek(1) is '$' or '?' or '^') return end + 1;
        if (!IsNamePart(Peek(1)) && Peek(1) != ':') return 0;
        do end++;
        while (end < Source.Length && (IsNamePart(Source[end]) || Source[end] == '?' || Source[end] == ':' && !(end + 1 < Source.Length && Source[end + 1] == ':')));
        return end;
    }

    // In a command, other characters behind the name make it a part of a longer word, as in $HOME/x.
    private bool IsVariable(int end)
    {
        char next = end < Source.Length ? Source[end] : End;
        if (EndsWord(next)) return true;
        return Peek(1) switch
        {
            '$' or '?' or '^' => false,
            '{' => next is '.' or '[',
            _ => next is '.' or '[' or '=' or ':'
        };
    }

    // .Name, ::Name and [index] directly behind a value.
    private void ReadMembers(StringBuilder word, bool expression)
    {
        while (true)
        {
            while (At("<#")) SkipComment();
            if (Current == '[' || At("?["))
            {
                if (Current == '?') Position++;
                ReadBracket(word, ']');
                // Nobody knows the text of an element or a member.
                word.Append(Hole);
                continue;
            }
            int length = At("::") || At("?.") ? 2 : Current == '.' && Peek(1) != '.' ? 1 : 0;
            if (length == 0 || !expression && (IsBlank(Peek(length)) || Peek(length) is '\n' or End)) return;
            word.Append(Source, Position, length);
            Position += length;
            SkipBlanks(lines: true);
            if (IsNamePart(Current)) word.Append(ReadName());
            else if (!ReadValue(word, expression: true)) throw new UnreadableCommandException(Unclear);
            word.Append(Hole);
            if (Current is not ('(' or '{')) continue;
            Reading.Invokes = true;
            ReadValue(word, expression: true);
        }
    }

    // An index or the arguments of an attribute. Line ends have no meaning in them.
    private void ReadBracket(StringBuilder word, char close)
    {
        Enter();
        word.Append(Source[Position++]);
        while (true)
        {
            SkipBlanks(lines: true);
            if (AtEnd) throw new UnreadableCommandException(NotClosed);
            if (Current == close) break;
            ReadOperand(word);
        }
        word.Append(Source[Position++]);
        Leave();
    }

    // [int], [List[string]] or [Parameter(Mandatory)]
    private void ReadType(StringBuilder word)
    {
        Enter();
        word.Append(Source[Position++]);
        while (Current != ']')
        {
            char c = Current;
            if (c == '[') ReadType(word);
            else if (c == '(') ReadBracket(word, ')');
            else if (IsNamePart(c) || IsBlank(c) || c is '.' or '+' or ',' or '`')
            {
                word.Append(c);
                Position++;
            }
            else throw new UnreadableCommandException(AtEnd ? NotClosed : Unclear);
        }
        word.Append(Source[Position++]);
        Leave();
    }

    // A value with its members, or an operator.
    private void ReadOperand(StringBuilder word)
    {
        char c = Current;
        if (ReadValue(word, expression: true)) ReadMembers(word, expression: true);
        else if (c == '[')
        {
            ReadType(word);
            ReadMembers(word, expression: true);
        }
        else if (Number().Match(Source, Position) is { Success: true, Length: var length })
        {
            word.Append(Source, Position, length);
            Position += length;
        }
        // A digit without a number starts the name of a program.
        else if (IsNamePart(c) && !char.IsDigit(c)) word.Append(ReadName());
        else if (c is '-' or '+' or '*' or '/' or '%' or '!' or ',' or '.' or '?' or ':' or '=')
        {
            word.Append(c);
            Position++;
            if (c == '-') while (char.IsAsciiLetter(Current)) word.Append(Source[Position++]);
            else if (c == '.' && Current == '.') word.Append(Source[Position++]);
        }
        else
        {
            RefuseTypographic(c);
            throw new UnreadableCommandException(Unclear);
        }
    }

    private string ReadName()
    {
        int start = Position;
        while (IsNamePart(Current)) Position++;
        return Source[start..Position];
    }

    // In a string, a typographic quote ends the text like a plain one.
    private void ReadLiteral(StringBuilder word)
    {
        for (Position++; ; word.Append(Source[Position++]))
        {
            if (AtEnd) throw new UnreadableCommandException(NotClosed);
            if (Current is >= '\u2018' and <= '\u201b') RefuseTypographic(Current);
            if (Current != '\'') continue;
            Position++;
            if (Current is >= '\u2018' and <= '\u201b') RefuseTypographic(Current);
            if (Current != '\'') return;
        }
    }

    private void ReadQuoted(StringBuilder word)
    {
        Position++;
        while (true)
        {
            if (AtEnd) throw new UnreadableCommandException(NotClosed);
            if (Current is >= '\u201c' and <= '\u201e') RefuseTypographic(Current);
            if (Current == '`') ReadEscape(word, quoted: true);
            else if (Current == '$') ReadExpansion(word, hereString: false);
            else if (Current != '"') word.Append(Source[Position++]);
            else
            {
                Position++;
                if (Current is >= '\u201c' and <= '\u201e') RefuseTypographic(Current);
                if (Current != '"') return;
                word.Append(Source[Position++]);
            }
        }
    }

    private void ReadEscape(StringBuilder word, bool quoted)
    {
        char next = Peek(1);
        if (next == End) throw new UnreadableCommandException("it ends in an escape character");
        // The line goes on only if white space stands in front of the escape character. Here the line end belongs to the word.
        if (!quoted && next == '\n') throw new UnreadableCommandException("white space is missing in front of the escape character at the end of a line");
        if (!quoted && At("`u{")) throw new UnreadableCommandException("Windows PowerShell and PowerShell 7 read an escape sequence in different ways");
        // Letters and digits can stand for a control character.
        word.Append(next is '0' or 'a' or 'b' or 'e' or 'f' or 'n' or 'r' or 't' or 'u' or 'v' ? Hole : next);
        Position += 2;
    }

    private void ReadExpansion(StringBuilder word, bool hereString)
    {
        if (Peek(1) == '(')
        {
            ReadSubexpression(hereString);
            word.Append(Hole);
        }
        else if (EndOfVariable() is > 0 and var end)
        {
            Position = end;
            word.Append(Hole);
        }
        else word.Append(Source[Position++]);
    }

    // PowerShell first looks for the end of $(..) in a string. It counts the brackets, also those in quotes and comments, and reads
    // two double quotes as one.
    private void ReadSubexpression(bool hereString)
    {
        var text = new StringBuilder();
        int open = 1;
        for (Position += 2; ; Position++)
        {
            if (AtEnd) throw new UnreadableCommandException(NotClosed);
            if (Current is >= '\u201c' and <= '\u201e') RefuseTypographic(Current);
            if (!hereString && Current is '`' or '"' && Peek(1) == '"') Position++;
            else if (Current == '(') open++;
            else if (Current == ')' && --open == 0) break;
            text.Append(Current);
        }
        Position++;
        ReadText(text.ToString(), powerShell: true);
    }

    private void ReadHereString(StringBuilder word)
    {
        char quote = Peek(1);
        for (Position += 2; IsBlank(Current); ) Position++;
        if (Current != '\n') throw new UnreadableCommandException("a here-string starts with text in its first line");
        int start = word.Length;
        while (true)
        {
            if (AtEnd) throw new UnreadableCommandException(NotClosed);
            if (quote == '"' && Current == '`') ReadEscape(word, quoted: true);
            else if (quote == '"' && Current == '$') ReadExpansion(word, hereString: true);
            else if (Current != '\n' || Peek(2) != '@') word.Append(Source[Position++]);
            else if (Peek(1) == quote) break;
            else
            {
                RefuseTypographic(Peek(1));
                word.Append(Source[Position++]);
            }
        }
        Position += 3;
        // The first line end does not belong to the text.
        if (word.Length > start) word.Remove(start, 1);
    }

    private void ReadRedirect(ShellCommand command)
    {
        if (Current == '<') throw new UnreadableCommandException("PowerShell has no input redirection");
        // The number of a stream, or all of them.
        bool stream = Current != '>', errors = Current is '2' or '*';
        Position += stream ? 2 : 1;
        if (stream && Current == '&' && Peek(1) is '1' or '2')
        {
            Position += 2;
            return;
        }
        if (Current == '>') Position++;
        SkipBlanks();
        if (AtRedirect() || Current is '&' or '-') throw new UnreadableCommandException("a redirection has no target");
        int start = Position;
        var target = new StringBuilder();
        ReadWord(target);
        if (UipCalls.IsCode(target.ToString())) throw new UnreadableCommandException("the name of a file could be code");
        if (Source.AsSpan(start, Position - start).Equals("$null", StringComparison.OrdinalIgnoreCase)) return;
        command.Redirected = true;
        Errors |= errors;
    }
}
