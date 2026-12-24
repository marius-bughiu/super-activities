using System.Text;
using System.Text.RegularExpressions;

namespace Super.Cli.Guard;

/// <summary>Reads the common part of Windows PowerShell and PowerShell 7.</summary>
internal sealed partial class PowerShellScript(string text, int depth) : ShellScript(text, depth)
{
    protected override void ReadList(char? close)
    {
        var command = Reading = new();
        bool called = false;
        // A pipe can end a line or start the next one.
        bool piped = false;
        PipeStage? before = null;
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
            (command, called) = (Reading = new(), false);
        }

        while (true)
        {
            if (AtEnd)
            {
                if (close != null) throw new UnreadableCommandException("a quote or bracket is not closed");
                Finish();
                return;
            }
            char c = Current;
            if (c is ' ' or '\t' or '\r') Position++;
            else if (At("`\n")) Position += 2;
            else if (At("`\r\n")) Position += 3;
            else if (c == '#') SkipLine();
            else if (At("<#"))
            {
                int end = Source.IndexOf("#>", Position, StringComparison.Ordinal);
                if (end < 0) throw new UnreadableCommandException("a comment is not closed");
                Position = end + 2;
            }
            else if (c == close)
            {
                Finish();
                Position++;
                return;
            }
            else if (c == '&' && Peek(1) != '&' && command.Words.Count == 0)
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
                Position += twice ? 2 : 1;
            }
            else if (c is ')' or '}') throw new UnreadableCommandException("a bracket is not balanced");
            else if (c is '<' or '>') ReadRedirect(command);
            else if (command.Words.Count == 0 && !called && SkipAssignment()) { }
            else
            {
                bool first = command.Words.Count == 0 && !called;
                int start = Position;
                if (first) command.Expression = c is '$' or '(' or '@' or '[' or '"' or '\'' or '-' or '+' or '!' || char.IsAsciiDigit(c);
                string word = ReadWord();
                // The number of a stream, or all of them. A variable or a quoted number is an argument.
                if (Current == '>' && Source.AsSpan(start, Position - start) is "*" or [>= '1' and <= '6'])
                {
                    command.Expression &= !first;
                    ReadRedirect(command, errors: word is "2" or "\0");
                }
                else
                {
                    // The name of a program can start with a digit, as in 7z.
                    if (first && char.IsAsciiDigit(c) && word.Any(char.IsAsciiLetter)) command.Expression = false;
                    if (first) command.Condition = Source[start..Position].ToLowerInvariant() is "if" or "elseif" or "while";
                    command.Words.Add(word);
                }
            }
        }
    }

    // The parameters OutVariable and PipelineVariable of every cmdlet and Variable of Tee-Object. The command set is Set-Variable,
    // and any later command can call a function.
    [GeneratedRegex(@"(?i)\A-(?:ov|pv|outv[a-z]*|pi[a-z]*|va[a-z]*)(?::|\z)", RegexOptions.CultureInvariant)]
    private static partial Regex KeepsOutput();

    // $x = command
    private bool SkipAssignment()
    {
        if (Current != '$') return false;
        int end = Position + 1;
        while (end < Source.Length && (IsName(Source[end]) || Source[end] == ':')) end++;
        while (end < Source.Length && Source[end] is ' ' or '\t') end++;
        if (end < Source.Length && Source[end] is '+' or '-' or '*' or '/') end++;
        if (end >= Source.Length || Source[end] != '=') return false;
        Position = end + 1;
        Stage.Pipeline.Assigned = true;
        return true;
    }

    private string ReadWord()
    {
        var word = new StringBuilder();
        while (!AtEnd)
        {
            char c = Current;
            if (c is ' ' or '\t' or '\r' or '\n' or ';' or '&' or '|' or ')' or '}' or '<' or '>') break;
            if (c is '(' or '{')
            {
                // A bracket that touches its command, as in "if(..){..}", starts a new word.
                if (word.Length > 0 && word[^1] != '@') break;
                Position++;
                if (c == '(') ReadNested(')');
                else ReadGroup('}');
                word.Append(Hole);
            }
            else if (At("@'\n") || At("@'\r\n") || At("@\"\n") || At("@\"\r\n")) ReadHereString(word);
            else if (c == '\'') ReadLiteral(word);
            else if (c == '"') ReadQuoted(word);
            else if (c == '`') ReadEscape(word);
            else if (c == '$') ReadExpansion(word);
            // PowerShell accepts typographic quotes and dashes in place of the plain ones.
            else if (c is >= '\u2013' and <= '\u201f') throw new UnreadableCommandException("it uses typographic quotes or dashes");
            else if (At("--%")) throw new UnreadableCommandException("it stops parsing with --%");
            else
            {
                // A comma makes an array, @name passes stored arguments and a lone ? is an alias of Where-Object.
                bool splat = c == '@' && word.Length == 0 && IsName(Peek(1)) && !At("@uipath/") && !At("@uipath\\");
                bool pattern = c == '*' || c == '?' && !(word.Length == 0 && Peek(1) is ' ' or '{');
                word.Append(splat || pattern || c == ',' ? Hole : c);
                // $x.Name='text' without spaces. SkipAssignment reads only plain variables.
                Stage.Pipeline.Assigned |= c == '=' && Reading.Expression;
                Position++;
            }
        }
        return word.ToString();
    }

    private void ReadLiteral(StringBuilder word)
    {
        for (Position++; ; Position++)
        {
            int end = Find('\'');
            word.Append(Source, Position, end - Position);
            Position = end + 1;
            if (Current != '\'') return;
            word.Append('\'');
        }
    }

    private void ReadQuoted(StringBuilder word)
    {
        for (Position++; ;)
        {
            if (AtEnd) throw new UnreadableCommandException("a quote or bracket is not closed");
            if (At("\"\""))
            {
                word.Append('"');
                Position += 2;
            }
            else if (Current == '"')
            {
                Position++;
                return;
            }
            else if (Current == '`') ReadEscape(word);
            else if (Current == '$') ReadExpansion(word);
            else word.Append(Source[Position++]);
        }
    }

    private void ReadEscape(StringBuilder word)
    {
        char next = Peek(1);
        if (next == '\uffff') throw new UnreadableCommandException("it ends in an escape character");
        // Letters and digits can stand for a control character.
        if (next is '\r' && Peek(2) == '\n') Position++;
        else if (next != '\n') word.Append(next is '0' or 'a' or 'b' or 'e' or 'f' or 'n' or 'r' or 't' or 'u' or 'v' ? Hole : next);
        Position += 2;
    }

    private void ReadExpansion(StringBuilder word)
    {
        Position++;
        if (Current == '(')
        {
            Position++;
            ReadNested(')');
        }
        else if (Current == '{') Position = Find('}') + 1;
        else if (IsName(Current) || Current == ':') while (IsName(Current) || Current == ':') Position++;
        else if (Current is '$' or '?' or '^') Position++;
        else
        {
            word.Append('$');
            return;
        }
        word.Append(Hole);
    }

    private void ReadHereString(StringBuilder word)
    {
        char quote = Peek(1);
        int end = Source.IndexOf($"\n{quote}@", Position, StringComparison.Ordinal);
        if (end < 0) throw new UnreadableCommandException("a quote or bracket is not closed");
        string text = Source[(Source.IndexOf('\n', Position) + 1)..Math.Max(end, Source.IndexOf('\n', Position) + 1)];
        if (quote == '"' && text.Contains('$')) throw new UnreadableCommandException("a here-string inserts values");
        word.Append(text);
        Position = end + 3;
    }

    private void ReadRedirect(ShellCommand command, bool errors = false)
    {
        bool input = Current == '<';
        while (Current is '<' or '>') Position++;
        if (input) throw new UnreadableCommandException("PowerShell has no input redirection");
        if (Current == '&' && Peek(1) is '1' or '2')
        {
            Position += 2;
            return;
        }
        while (Current is ' ' or '\t') Position++;
        int start = Position;
        string target = ReadWord();
        if (target.Length == 0) throw new UnreadableCommandException("a redirection has no target");
        if (UipCalls.IsCode(target)) throw new UnreadableCommandException("the name of a file could be code");
        if (Source.AsSpan(start, Position - start).Equals("$null", StringComparison.OrdinalIgnoreCase)) return;
        command.Redirected = true;
        Errors |= errors;
    }
}
