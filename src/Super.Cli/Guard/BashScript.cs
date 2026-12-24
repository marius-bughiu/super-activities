using System.Text;
using System.Text.RegularExpressions;

namespace Super.Cli.Guard;

/// <summary>Reads the common part of sh, Bash and zsh.</summary>
internal sealed partial class BashScript(string text, int depth) : ShellScript(text, depth)
{
    // Each line of a document is compared with its marker.
    private const int MaxMarker = 256;

    // Here-documents whose text starts on the next line.
    private readonly Queue<(ShellCommand Command, string End, bool Literal, bool Tabs)> _pending = new();
    private int _brace = -1;

    protected override void ReadList(char? close)
    {
        if (close == null && SplitOperator().IsMatch(Source)) throw new UnreadableCommandException("a line ends inside an operator");
        var command = Reading = new();
        // The next line continues a line that ends in a pipe.
        bool piped = false;
        // Behind an assignment or a redirection a word such as if is the name of a program.
        bool started = false;
        // A plain sh ends the command at the & of &> and starts another one behind it.
        bool split = false;
        void Finish()
        {
            if (!command.IsEmpty) Add(command);
            (command, started, split) = (Reading = new(), false, false);
        }

        while (true)
        {
            if (AtEnd)
            {
                if (close != null || _pending.Count > 0) throw new UnreadableCommandException("a quote or bracket is not closed");
                Finish();
                return;
            }
            char c = Current;
            // A return character is part of a word.
            if (c is ' ' or '\t') Position++;
            else if (At("\\\n")) Position += 2;
            else if (c == '#') SkipLine();
            else if (c == '\n')
            {
                Finish();
                if (!piped) NextPipeline();
                Position++;
                ReadDocuments();
            }
            else if (At("&>") || c is '<' or '>' && Peek(1) != '(')
            {
                split |= c == '&' && command.Words.Count > 0;
                ReadRedirect(command);
                started = true;
            }
            else if (c is ';' or '&' or '|')
            {
                if (At(";;")) throw new UnreadableCommandException("it uses a case block");
                Finish();
                piped = c == '|' && Peek(1) != '|';
                if (piped) NextStage();
                else NextPipeline();
                Position += At("|&") || At("||") ? 2 : 1;
            }
            else if (c == close)
            {
                Finish();
                Position++;
                return;
            }
            else if (c == '(')
            {
                // Also refuses functions, arrays and arithmetic, where << has another meaning.
                if (!command.IsEmpty || Peek(1) == '(') throw new UnreadableCommandException("it uses an unsupported bracket");
                Position++;
                piped = false;
                ReadGroup(')');
            }
            else if (c == ')') throw new UnreadableCommandException("a bracket is not balanced");
            else
            {
                piped = false;
                int first = Commands.Count;
                string word = ReadWord(out int plain);
                // The output of a substitution becomes the value of a variable.
                if (IsAssignment(word)) for (int i = first; i < Commands.Count; i++) Commands[i].Stage.Pipeline.Assigned = true;
                bool reserved = plain == int.MaxValue && !started;
                bool number = Current is '<' or '>' && plain == int.MaxValue && word.Length > 0 && word.All(char.IsAsciiDigit);
                // Only Bash takes a longer number for a stream, such as 02.
                Errors |= number && word.Length > 1;
                if (number && word.Length == 1) ReadRedirect(command, word[0]);
                else if (split) throw new UnreadableCommandException("a word follows &>, which not every shell reads as a redirection");
                else if (command.Words.Count > 0) command.Words.Add(word);
                else if (IsAssignment(word) && word.IndexOf('=') < plain) command.Assignments.Add(word);
                else if (reserved && word is "case" or "esac" or "function" or "coproc")
                    throw new UnreadableCommandException($"it uses {word}");
                // The command after a reserved word counts, whatever the condition says.
                else if (reserved && word is "if" or "while" or "until" or "{")
                {
                    OpenGroup();
                    continue;
                }
                else if (reserved && word is "fi" or "done" or "}")
                {
                    CloseGroup();
                    continue;
                }
                else if (reserved && word is "then" or "elif" or "else" or "do" or "!") continue;
                else
                {
                    if (reserved && word is "for" or "select") OpenGroup();
                    command.Words.Add(word);
                }
                started = true;
            }
        }
    }

    private static bool IsAssignment(string word)
    {
        int equals = word.IndexOf('=');
        if (equals <= 0 || char.IsAsciiDigit(word[0])) return false;
        var name = word.AsSpan(0, equals);
        if (name[^1] == '+') name = name[..^1];
        foreach (char c in name)
            if (!IsName(c)) return false;
        return name.Length > 0;
    }

    /// <summary>Read one word.</summary>
    /// <param name="plain">
    /// How many of its characters stand before the first quote, escape character or expansion, or the largest number
    /// without one. A quoted "if" is a program, and "X"=1 sets no variable.
    /// </param>
    private string ReadWord(out int plain)
    {
        var word = new StringBuilder();
        plain = int.MaxValue;
        while (!AtEnd)
        {
            char c = Current;
            if (c is ' ' or '\t' or '\n' or ';' or '&' or '|' or ')' || c is '<' or '>' && Peek(1) != '(') break;
            if (At("\\\n"))
            {
                // The shell joins the lines before it looks for words.
                Position += 2;
                continue;
            }
            if (c is '\'' or '"' or '\\' or '$' or '`' or '<' or '>') plain = Math.Min(plain, word.Length);
            if (c is '<' or '>')
            {
                Position += 2;
                if (c == '<') ReadNested(')');
                else
                {
                    // The commands in >(..) read what this command writes, like the next stage of a pipe.
                    var stage = Stage;
                    NextStage();
                    ReadGroup(')');
                    Stage = stage;
                }
                word.Append(Hole);
            }
            else if (c == '(') throw new UnreadableCommandException("it uses an unsupported bracket");
            else if (c == '\'')
            {
                Position++;
                int end = Find('\'');
                word.Append(Source, Position, end - Position);
                Position = end + 1;
            }
            else if (c == '"') ReadQuoted(word);
            else if (c == '\\')
            {
                if (Peek(1) == '\uffff') throw new UnreadableCommandException("it ends in an escape character");
                word.Append(Peek(1));
                Position += 2;
            }
            else if (c is '$' or '`') ReadExpansion(word, quoted: false);
            else
            {
                // A pattern or a brace list can stand for other text.
                bool braces = c == '{' && !char.IsWhiteSpace(Peek(1)) && NextBrace() > Position + 1;
                // [ and [[ are commands of their own.
                bool command = word.Length == 0 || word.Length == 1 && word[0] == '[';
                bool pattern = c is '*' or '?' || c == '[' && !(command && Peek(1) is '[' or ' ');
                // In zsh, =uip at the start of a word is the path of uip.
                bool path = c == '=' && word.Length == 0 && plain == int.MaxValue && Peek(1) != '\uffff' && !char.IsWhiteSpace(Peek(1));
                word.Append(pattern || braces || path ? Hole : c);
                Position++;
            }
        }
        return word.ToString();
    }

    // Searching again for each opening brace would take too long in a line with many of them.
    private int NextBrace()
    {
        if (_brace < Position && Source.IndexOf('}', Position) is var next) _brace = next < 0 ? int.MaxValue : next;
        return _brace == int.MaxValue ? -1 : _brace;
    }

    private void ReadQuoted(StringBuilder word)
    {
        Position++;
        while (Current != '"')
        {
            if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
            if (Current is '$' or '`') ReadExpansion(word, quoted: true);
            else if (Current == '\\' && Peek(1) is '$' or '`' or '"' or '\\' or '\n')
            {
                if (Peek(1) != '\n') word.Append(Peek(1));
                Position += 2;
            }
            else word.Append(Source[Position++]);
        }
        Position++;
    }

    private void ReadExpansion(StringBuilder word, bool quoted)
    {
        if (Current == '`')
        {
            var nested = new StringBuilder();
            for (Position++; Current != '`'; Position++)
            {
                if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
                if (Current == '\\' && Peek(1) is '`' or '\\' or '$') Position++;
                nested.Append(Current);
            }
            Position++;
            ReadText(nested.ToString(), powerShell: false);
            word.Append(Hole);
            return;
        }

        Position++;
        while (At("\\\n")) Position += 2;
        char c = Current;
        if (c == '(')
        {
            if (Peek(1) == '(') throw new UnreadableCommandException("it uses arithmetic");
            Position++;
            ReadNested(')');
        }
        else if (c == '{')
        {
            Enter();
            Position++;
            // Bash 5.3, ksh and new versions of zsh run the text in ${ ..; }, ${| ..; } or ${{name} ..; }.
            if (char.IsWhiteSpace(Current) || Current is '|' or '{') throw new UnreadableCommandException("it runs commands in ${ ..; }");
            var content = new StringBuilder();
            while (Current != '}')
            {
                if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
                if (Current == '"') ReadQuoted(content);
                else if (Current is '$' or '`') ReadExpansion(content, quoted);
                else if (Current is '\'' or '\\') throw new UnreadableCommandException("it uses a quoted expansion");
                else if (Current is '<' or '>' && Peek(1) == '(') throw new UnreadableCommandException("it uses an unsupported bracket");
                else content.Append(Source[Position++]);
            }
            Position++;
            Leave();
            // In zsh a bracket holds flags, and in ksh commands.
            if (content.Length > 0 && content[0] == '(' && UipCalls.Mentions(content.ToString())) throw new UnreadableCommandException("it uses an unsupported bracket");
            // The text behind the name can become the value, as in ${X:-uip}. ${X:=uip} also stores it for other programs.
            var name = Parameter().Match(content.ToString());
            Use(name.Groups["name"].Value);
            // Another variable or a flag of zsh can name the variable.
            if (name.Groups["flags"].Value is ['!' or '(', ..]) Use("!");
            string sign = name.Groups["sign"].Value, value = content.ToString(name.Length, content.Length - name.Length);
            if (sign is not ("#" or "%") && UipCalls.Mentions(value))
            {
                if (sign.EndsWith('=')) throw new UnreadableCommandException("a variable names uip");
                word.Append(Hole).Append(value);
            }
        }
        else if (c == '\'' && !quoted)
        {
            // Only Bash and zsh drop the dollar sign. An escape sequence can spell any character.
            word.Append(Hole);
            for (Position++; Current != '\''; Position++)
            {
                if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
                // A plain sh ends the text here and reads the rest as commands.
                if (At("\\'")) throw new UnreadableCommandException("it escapes a quote in $'..'");
                if (Current == '\\')
                {
                    // In front of any other character zsh drops the backslash and Bash keeps it. The same goes for \u without a number.
                    Position++;
                    bool sequence = char.IsAsciiDigit(Current) || "abcefnrtvxCEMU\\\"?\n".Contains(Current);
                    if (sequence || Current == 'u') word.Append(Hole);
                    if (sequence || Current == 'u' && char.IsAsciiHexDigit(Peek(1))) continue;
                }
                word.Append(Current);
            }
            Position++;
            return;
        }
        else if (c == '"' && !quoted)
        {
            // Only Bash drops the dollar sign.
            word.Append(Hole);
            ReadQuoted(word);
            return;
        }
        else if (c == '[') throw new UnreadableCommandException("it uses arithmetic");
        else if (IsName(c)) Use(ReadName());
        // The last four are flags of zsh in front of a name.
        else if (c is '@' or '*' or '#' or '?' or '-' or '$' or '!' or '=' or '~' or '^' or '+')
        {
            int start = ++Position;
            if (c is not ('#' or '?' or '-' or '$' or '!')) Use(c is '@' or '*' ? "@" : ReadName());
            Position = start;
        }
        else
        {
            word.Append('$');
            return;
        }
        word.Append(Hole);
    }

    private string ReadName()
    {
        int start = Position;
        while (IsName(Current)) Position++;
        return Source[start..Position];
    }

    // $1 and ${@} are arguments of the shell.
    private void Use(string name) => Reading.Variables.Add(name.Length == 0 || name[0] is '@' or '*' || char.IsAsciiDigit(name[0]) ? "@" : name);

    // stream: Its number in front of the sign.
    private void ReadRedirect(ShellCommand command, char stream = '\0')
    {
        int start = Position;
        while (Current is '<' or '>' or '&' or '|') Position++;
        if (Current == '-' && Source[start..Position] == "<<") Position++;
        string sign = Source[start..Position];
        while (Current is ' ' or '\t') Position++;
        string target = ReadWord(out int plain);
        if (target.Length == 0) throw new UnreadableCommandException("a redirection has no target");
        Errors |= stream == '2' && target != "/dev/null";
        // Bash closes the stream at the dash and reads the rest as another word.
        if (sign.EndsWith('&') && target.Length > 1 && target[0] == '-') throw new UnreadableCommandException("a word follows a closed stream");
        if (sign is "<<" or "<<-")
        {
            if (target.Length > MaxMarker) throw new UnreadableCommandException("a here-document has a long end marker");
            command.Redirected = true;
            _pending.Enqueue((command, target, plain != int.MaxValue, sign == "<<-"));
        }
        else if (sign == "<<<")
        {
            command.Redirected = true;
            command.AddInput(target + "\n");
        }
        else if (UipCalls.IsCode(target)) throw new UnreadableCommandException("the name of a file could be code");
        // Joining the streams or dropping one changes nothing that matters here.
        else if (!(sign == ">&" && target is "1" or "2" || sign is ">" or "&>" && target == "/dev/null"))
            command.Redirected = true;
    }

    private void ReadDocuments()
    {
        while (_pending.TryDequeue(out var document))
        {
            var body = new StringBuilder();
            string? joined = null;
            while (true)
            {
                if (AtEnd) throw new UnreadableCommandException("a here-document is not closed");
                int end = Source.IndexOf('\n', Position);
                string line = Source[Position..(end < 0 ? Source.Length : end)];
                Position = end < 0 ? Source.Length : end + 1;
                if (document.Tabs) line = line.TrimStart('\t');
                // The shell joins a line that ends in a backslash with the next one. That can hide or build the end marker.
                string whole = joined + line;
                if (joined != null && (IsMarker(whole, document.End) || IsMarker(line, document.End)))
                    throw new UnreadableCommandException("a here-document has an unclear end");
                // The start of a longer line is enough to tell it from the marker. A backslash can also escape the next one.
                joined = document.Literal || (line.Length - line.AsSpan().TrimEnd('\\').Length) % 2 == 0 ? null
                    : whole.Length > document.End.Length + 1 ? whole[..(document.End.Length + 1)] : whole[..^1];
                if (IsMarker(line, document.End))
                {
                    // A return character belongs to the marker, so the shell could read on here.
                    if (line != document.End && !AtEnd) throw new UnreadableCommandException("a here-document has an unclear end");
                    break;
                }
                body.Append(line).Append('\n');
            }
            // Unless the end marker is quoted, the shell joins the lines and runs substitutions.
            string text = document.Literal ? body.ToString() : body.Replace("\\\n", "").ToString();
            document.Command.AddInput(text);
            if (document.Literal) continue;
            if (Substitution().IsMatch(text)) throw new UnreadableCommandException("a here-document runs commands");
            foreach (Match variable in Variable().Matches(text)) document.Command.Variables.Add(variable.Groups["name"].Value);
        }

        static bool IsMarker(string line, string end) => line.AsSpan().TrimEnd('\r').SequenceEqual(end.AsSpan().TrimEnd('\r'));
    }

    // The parts of |&, &>, <<- and 2> on two lines. Not every shell joins them, and a wrong guess would lose the end of a document,
    // an argument or the next program of a pipe.
    [GeneratedRegex(@"\|(?:\\\n)+&|&(?:\\\n)+>|<(?:\\\n)+-|[0-9](?:\\\n)+[<>]", RegexOptions.CultureInvariant)]
    private static partial Regex SplitOperator();
    [GeneratedRegex(@"\$\(|`|\$\{[\s|({]", RegexOptions.CultureInvariant)]
    private static partial Regex Substitution();
    [GeneratedRegex(@"\$\{?(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();
    // The start of ${..}: flags of zsh, a name, a number or a special character, and the sign in front of the text. Behind
    // # and % the text is a pattern that the shell cuts off.
    [GeneratedRegex(@"\A(?<flags>(?:\([^)]*\))?[#!=~^+]*)(?<name>[A-Za-z_][A-Za-z0-9_]*|[0-9]+|[@*#?$!-])?(?<sign>:?[-=+?]|[#%])?", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();
}
