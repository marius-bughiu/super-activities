using System.Globalization;
using System.Text;

namespace Super.Shared;

internal enum TokenKind { None, Word, Text, Symbol, Comment }

// Member marks a word after a dot, such as Length in text.Length. Type is what the last character
// of a VB name says about it, as in Dim password$. A number is a text with the type Number. Position is where the token
// starts in the source.
internal readonly record struct Token(TokenKind Kind, string Value, bool Member = false, string? Type = null, int Position = 0)
{
    internal const string Number = "Number";
    internal bool IsNumber => Kind == TokenKind.Text && Type == Number;
    internal bool Is(string symbol) => Kind == TokenKind.Symbol && Value == symbol;
    internal bool IsOpen => Kind == TokenKind.Symbol && Value is "(" or "[" or "{";
    internal bool IsClose => Kind == TokenKind.Symbol && Value is ")" or "]" or "}";
}

// Splits a VB or C# expression, or the statements of Invoke Code, into words, decoded text and
// symbols. The analyzer model exposes source text only, and a package rule has no compiler.
// Interpolated text becomes a concatenation: $"a{b}" reads as ("a" + (b) + "").
internal sealed class TokenReader
{
    private const int MaxInterpolation = 16;
    private const int MaxTypeArguments = 256;
    private static readonly string[] Pairs = [":=", "=>", "==", "!=", "<>", "<=", ">=", "&&", "||", "??", "+=", "&="];
    private readonly string _source;
    private readonly bool _csharp;
    private readonly int _maxTokens;
    private readonly List<Token> _tokens = [];
    private int _index;
    private int _start;
    private int _interpolation;
    private bool _complete = true;

    private TokenReader(string source, bool csharp, int maxTokens) => (_source, _csharp, _maxTokens) = (source, csharp, maxTokens);

    internal static IReadOnlyList<Token> Read(string source, bool csharp) => Read(source, csharp, int.MaxValue, out _);

    // complete is false if the source has more tokens, or code inside of too many interpolated texts. That code reads as text.
    internal static IReadOnlyList<Token> Read(string source, bool csharp, int maxTokens, out bool complete)
    {
        var reader = new TokenReader(source, csharp, maxTokens);
        reader.Code(hole: false);
        complete = reader._complete;
        return reader._tokens;
    }

    // Reads until the end of the source or of an interpolation hole.
    private void Code(bool hole)
    {
        int depth = 0;
        while (_index < _source.Length)
        {
            _start = _index;
            char c = _source[_index];
            if (hole && depth == 0 && c is '}' or ':' or ',')
                return;
            if (char.IsWhiteSpace(c))
                Space(c, depth);
            else if (_csharp ? c == '/' && Peek(1) is '/' or '*' : c is '\'' or '\u2018' or '\u2019' || IsRemark())
                Comment();
            else if (!TryText() && !TryWord())
                Symbol(ref depth);
        }
    }

    // VB ends a statement at a line break unless the line stops at an operator.
    private void Space(char c, int depth)
    {
        _index++;
        if (c == '\n' && !_csharp && depth == 0 && _interpolation == 0
            && _tokens is [.., var last] && (last.Kind != TokenKind.Symbol || last.IsClose))
            Add(TokenKind.Symbol, "\n");
    }

    // VB also starts a comment with the word REM, except in [Rem] or as part of a longer word.
    private bool IsRemark() => Peek(0) is 'R' or 'r' && Peek(1) is 'E' or 'e' && Peek(2) is 'M' or 'm' && !IsWord(Peek(3));

    private void Comment()
    {
        bool block = _csharp && Peek(1) == '*';
        int start = _index + (_csharp ? 2 : IsRemark() ? 3 : 1);
        int end = _source.IndexOf(block ? "*/" : "\n", Math.Min(start, _source.Length), StringComparison.Ordinal);
        if (end < 0)
            end = _source.Length;
        if (start < end)
            Add(TokenKind.Comment, _source[start..end]);
        _index = Math.Min(_source.Length, block ? end + 2 : end);
    }

    private bool TryText()
    {
        int start = _index, dollars = 0;
        bool verbatim = !_csharp;
        // Without the limit, each sign of a long run would read the rest of it again.
        for (; _index - start < MaxInterpolation && Peek(0) is '$' or '@'; _index++)
            if (Peek(0) == '$')
                dollars++;
            else if (_csharp)
                verbatim = true;
            else
                break;
        if (_csharp && _index == start && Peek(0) == '\'')
        {
            _index++;
            Text(1, false, 0, '\'');
            return true;
        }
        if (!IsQuote(Peek(0)))
        {
            _index = start;
            return false;
        }
        int quotes = _csharp && !verbatim && Run('"') is > 2 and var run ? run : 1;
        _index += quotes;
        if (dollars > 0 && _interpolation == MaxInterpolation)
            (dollars, _complete) = (0, false);
        Text(quotes, verbatim, dollars, '"');
        // "a"c is a VB character.
        if (!_csharp && Peek(0) is 'c' or 'C' && !IsWord(Peek(1)))
            _index++;
        return true;
    }

    private void Text(int quotes, bool verbatim, int dollars, char quote)
    {
        bool raw = quotes > 2;
        var text = new StringBuilder();
        if (dollars > 0)
            Add(TokenKind.Symbol, "(");
        while (_index < _source.Length)
        {
            char c = _source[_index];
            // Fewer quotes than at the start belong to a raw text.
            if (raw && c == '"' && Run('"') is var few && few < quotes)
            {
                text.Append('"', few);
                _index += few;
            }
            else if (quote == '"' ? IsQuote(c) : c == quote)
            {
                _index += quotes;
                if (raw || !verbatim || !IsQuote(Peek(0)))
                    break;
                text.Append('"');
                _index++;
            }
            else if (c == '\\' && !verbatim && !raw)
                Escape(text);
            else if (dollars > 0 && !raw && c is '{' or '}' && Peek(1) == c)
            {
                text.Append(c);
                _index += 2;
            }
            else if (dollars > 0 && c == '{' && (!raw || Run('{') >= dollars))
            {
                _index += raw ? dollars : 1;
                Hole(text, raw ? dollars : 1);
            }
            else
            {
                text.Append(c);
                _index++;
            }
        }
        Add(TokenKind.Text, text.ToString());
        if (dollars > 0)
            Add(TokenKind.Symbol, ")");
    }

    private void Hole(StringBuilder text, int braces)
    {
        Add(TokenKind.Text, text.ToString());
        text.Clear();
        Add(TokenKind.Symbol, "+");
        Add(TokenKind.Symbol, "(");
        _interpolation++;
        Code(hole: true);
        _interpolation--;
        // Skip the alignment and format that follow the value.
        while (_index < _source.Length && _source[_index] != '}')
            _index++;
        _index += braces;
        Add(TokenKind.Symbol, ")");
        Add(TokenKind.Symbol, "+");
    }

    private void Escape(StringBuilder text)
    {
        char c = Peek(1);
        _index += 2;
        int digits = c switch { 'u' => 4, 'x' => 4, 'U' => 8, _ => 0 };
        if (digits == 0)
        {
            text.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => ' ', _ => c });
            return;
        }
        int end = _index;
        while (end < _source.Length && end - _index < digits && Uri.IsHexDigit(_source[end]))
            end++;
        if (int.TryParse(_source.AsSpan(_index, end - _index), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
            text.Append((char)code);
        _index = end;
    }

    private bool TryWord()
    {
        char c = Peek(0);
        // [name] in VB and @name in C# escape a keyword.
        bool escaped = c == (_csharp ? '@' : '[') && IsWord(Peek(1)) && !char.IsDigit(Peek(1));
        int start = _index + (escaped ? 1 : 0);
        if (!IsWord(Letter(start, out _)))
            return false;
        int end = start;
        bool number = char.IsDigit(_source[start]);
        while (end < _source.Length && (IsWord(_source[end])
            || number && _source[end] == '.' && end + 1 < _source.Length && char.IsDigit(_source[end + 1])))
            end++;
        string word = number ? _source[start..end] : Name(start, ref end);
        _index = escaped && !_csharp && end < _source.Length ? end + 1 : end;
        // A single underscore continues a VB line. In C# it can be a name.
        if (!_csharp && end - start == 1 && _source[start] == '_')
        {
            while (char.IsWhiteSpace(Peek(0)))
                _index++;
            return true;
        }
        Add(number ? TokenKind.Text : TokenKind.Word, word, number ? Token.Number : escaped ? null : TypeCharacter());
        SkipTypeArguments();
        return true;
    }

    // Invisible formatting signs can stand between the letters of a name. C# ignores them, so no word has them here.
    private string Name(int start, ref int end)
    {
        if (Letter(end, out int next) is var c && !IsWord(c) && !IsFormatting(c))
            return _source[start..end];
        var name = new StringBuilder().Append(_source, start, end - start);
        for (; IsWord(c) || IsFormatting(c); c = Letter(end, out next))
        {
            if (!IsFormatting(c))
                name.Append(c);
            end = next;
        }
        return name.ToString();
    }

    // The sign at this place and the place behind it. C# can write a letter of a name as \u0063.
    private char Letter(int index, out int next)
    {
        char c = index < _source.Length ? _source[index] : '\uFFFF';
        next = index + 1;
        int digits = _csharp && c == '\\' && next < _source.Length ? _source[next] switch { 'u' => 4, 'U' => 8, _ => 0 } : 0;
        if (digits == 0 || next + digits >= _source.Length
            || !uint.TryParse(_source.AsSpan(next + 1, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint code) || code > char.MaxValue)
            return c;
        next += digits + 1;
        return (char)code;
    }

    // password$ is a String in VB and count% an Integer. An ampersand joins text far more often
    // than it marks a Long, and row!Id reads a column.
    private string? TypeCharacter()
    {
        if (_csharp || IsQuote(Peek(1)) || Peek(0) == '!' && (IsWord(Peek(1)) || Peek(1) == '['))
            return null;
        string? type = Peek(0) switch { '$' => "String", '%' => "Integer", '@' => "Decimal", '!' => "Single", '#' => "Double", _ => null };
        _index += type is null ? 0 : 1;
        return type;
    }

    // row.Field(Of String)("Id") and row.Field<string>("Id") read like row.Field("Id").
    private void SkipTypeArguments()
    {
        if (_csharp ? Peek(0) != '<' : Peek(0) != '(' || Peek(1) is not ('O' or 'o') || Peek(2) is not ('F' or 'f') || Peek(3) != ' ')
            return;
        int depth = 0, limit = Math.Min(_source.Length, _index + MaxTypeArguments);
        for (int i = _index; i < limit; i++)
            if (_source[i] is '<' or '(')
                depth++;
            else if (_source[i] is '>' or ')' && --depth == 0)
            {
                if (i + 1 < _source.Length && _source[i + 1] == '(')
                    _index = i + 1;
                return;
            }
            else if (!IsWord(_source[i]) && _source[i] is not ('>' or ')' or ' ' or '.' or ',' or '?' or '[' or ']'))
                return;
    }

    private void Symbol(ref int depth)
    {
        char c = _source[_index], next = Peek(1);
        // Null-conditional access and namespace aliases both lead to a member.
        if (c == '?' && next == '.' || c == ':' && next == ':')
        {
            Add(TokenKind.Symbol, ".");
            _index += 2;
            return;
        }
        // row?["Id"] reads like row["Id"], and row!Id is short for row("Id") in VB.
        if (c == '?' && next == (_csharp ? '[' : '('))
        {
            _index++;
            return;
        }
        if (!_csharp && c == '!' && IsWord(next))
        {
            int end = ++_index;
            while (end < _source.Length && IsWord(_source[end]))
                end++;
            // The first token can be one too many. Then _index is at the end of the source.
            string name = _source[_index..end];
            Add(TokenKind.Symbol, "(");
            Add(TokenKind.Text, name);
            Add(TokenKind.Symbol, ")");
            _index = end;
            return;
        }
        string? pair = c == '?' && next == '?' && Peek(2) == '=' ? "??=" : Array.Find(Pairs, candidate => candidate[0] == c && candidate[1] == next);
        depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;
        Add(TokenKind.Symbol, pair ?? c.ToString());
        _index += pair?.Length ?? 1;
    }

    private void Add(TokenKind kind, string value, string? type = null)
    {
        if (_tokens.Count < _maxTokens)
            _tokens.Add(new(kind, value, kind == TokenKind.Word && _tokens.Count > 0 && _tokens[^1].Is("."), type, _start));
        else
            (_index, _complete) = (_source.Length, false);
    }

    private char Peek(int offset) => _index + offset < _source.Length ? _source[_index + offset] : '\uFFFF';
    private bool IsQuote(char c) => c == '"' || !_csharp && c is '\u201C' or '\u201D' or '\uFF02';

    // Thai and Hindi write many vowels as marks. The other categories are rare, but both languages allow them in a name.
    private static bool IsWord(char c) => c == '_' || char.IsLetterOrDigit(c) || c > '\u007F' && char.GetUnicodeCategory(c) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.LetterNumber or UnicodeCategory.ConnectorPunctuation;

    internal static bool IsFormatting(char c) => c > '\u007F' && char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private int Run(char c)
    {
        int end = _index;
        while (end < _source.Length && _source[end] == c)
            end++;
        return end - _index;
    }
}
