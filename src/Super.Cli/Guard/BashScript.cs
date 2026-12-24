using System.Text;

namespace Super.Cli.Guard;

/// <summary>Reads the common part of sh, Bash and zsh.</summary>
internal sealed class BashScript(string text, int depth) : ShellScript(text, depth)
{
    // Each line of a document is compared with its marker.
    private const int MaxMarker = 256;

    // Here-documents whose text starts on the next line.
    private readonly Queue<(ShellCommand Command, string End, bool Literal, bool Tabs, bool Return)> _pending = new();
    private int _brace = -1;

    protected override void ReadList(char? close)
    {
        var command = Reading = new();
        // The next line continues a line that ends in a pipe.
        bool piped = false;
        void Finish()
        {
            if (!command.IsEmpty) Add(command);
            command = Reading = new();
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
            if (c is ' ' or '\t' or '\r') Position++;
            else if (At("\\\n")) Position += 2;
            else if (c == '#') SkipLine();
            else if (c == '\n')
            {
                Finish();
                if (!piped) NextPipeline();
                Position++;
                ReadDocuments();
            }
            else if (At("&>")) ReadRedirect(command);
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
            else if (c is '<' or '>' && Peek(1) != '(') ReadRedirect(command);
            else
            {
                piped = false;
                bool bare = c is not ('"' or '\'' or '\\');
                int first = Commands.Count;
                string word = ReadWord();
                // The output of a substitution becomes the value of a variable.
                if (IsAssignment(word)) for (int i = first; i < Commands.Count; i++) Commands[i].Assigned = true;
                if (Current is '<' or '>' && word.Length > 0 && word.All(char.IsAsciiDigit)) ReadRedirect(command);
                else if (command.Words.Count > 0) command.Words.Add(word);
                else if (bare && IsAssignment(word)) command.Assignments.Add(word);
                else if (bare && word is "case" or "esac" or "function" or "coproc")
                    throw new UnreadableCommandException($"it uses {word}");
                // The command after a reserved word counts, whatever the condition says.
                else if (bare && word is "if" or "while" or "until" or "{") OpenGroup();
                else if (bare && word is "fi" or "done" or "}") CloseGroup();
                else if (!(bare && word is "then" or "elif" or "else" or "do" or "!"))
                {
                    if (bare && word is "for" or "select") OpenGroup();
                    command.Words.Add(word);
                }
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

    private string ReadWord()
    {
        var word = new StringBuilder();
        while (!AtEnd)
        {
            char c = Current;
            if (c is ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or ')') break;
            if (c is '<' or '>')
            {
                if (Peek(1) != '(') break;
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
                if (Peek(1) != '\n') word.Append(Peek(1));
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
                word.Append(pattern || braces ? Hole : c);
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
            var ignored = new StringBuilder();
            while (Current != '}')
            {
                if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
                if (Current == '"') ReadQuoted(ignored);
                else if (Current is '$' or '`') ReadExpansion(ignored, quoted);
                else if (Current is '\'' or '\\') throw new UnreadableCommandException("it uses a quoted expansion");
                else Position++;
            }
            Position++;
            Leave();
        }
        else if (c == '\'' && !quoted)
        {
            // $'..' can spell any character with an escape sequence.
            for (Position++; Current != '\''; Position++)
            {
                if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
                if (Current == '\\') Position++;
            }
            Position++;
        }
        else if (c == '"' && !quoted)
        {
            ReadQuoted(word);
            return;
        }
        else if (c == '[') throw new UnreadableCommandException("it uses arithmetic");
        else if (IsName(c)) while (IsName(Current)) Position++;
        else if (c is '@' or '*' or '#' or '?' or '-' or '$' or '!') Position++;
        else
        {
            word.Append('$');
            return;
        }
        word.Append(Hole);
    }

    private void ReadRedirect(ShellCommand command)
    {
        int start = Position;
        while (Current is '<' or '>' or '&' or '|') Position++;
        if (Current == '-' && Source[start..Position] == "<<") Position++;
        string sign = Source[start..Position];
        while (Current is ' ' or '\t') Position++;
        int targetStart = Position;
        string target = ReadWord();
        if (target.Length == 0) throw new UnreadableCommandException("a redirection has no target");
        if (sign is "<<" or "<<-")
        {
            if (target.Length > MaxMarker) throw new UnreadableCommandException("a here-document has a long end marker");
            command.Redirected = true;
            bool literal = Source.AsSpan(targetStart, Position - targetStart).IndexOfAny('\'', '"', '\\') >= 0;
            _pending.Enqueue((command, target, literal, sign == "<<-", Current == '\r'));
        }
        else if (sign == "<<<")
        {
            command.Redirected = true;
            command.AddInput(target + "\n");
        }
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
                if (joined != null && (whole == document.End || line.TrimEnd('\r') == document.End))
                    throw new UnreadableCommandException("a here-document has an unclear end");
                // The start of a longer line is enough to tell it from the marker.
                joined = document.Literal || !line.EndsWith('\\') ? null
                    : whole.Length > document.End.Length + 1 ? whole[..(document.End.Length + 1)] : whole[..^1];
                if (line.TrimEnd('\r') == document.End)
                {
                    // A return character belongs to the marker, so the shell could read on here.
                    if (line.EndsWith('\r') != document.Return && !AtEnd) throw new UnreadableCommandException("a here-document has an unclear end");
                    break;
                }
                body.Append(line).Append('\n');
            }
            string text = body.ToString();
            document.Command.AddInput(text);
            // The shell runs substitutions in a document unless its end marker is quoted.
            if (!document.Literal && (text.Contains("$(", StringComparison.Ordinal) || text.Contains('`')))
                throw new UnreadableCommandException("a here-document runs commands");
        }
    }
}
