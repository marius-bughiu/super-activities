using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>
/// What the values in an expression are. A value is a credential where a text would be one, as in "Password=" &amp; code or
/// Connect(password:=code). So the check for texts decides, with a sample in the place of the value. A call can return any value
/// that it gets, as in "Password=" &amp; Decode(code), and so can a condition or a list.
/// </summary>
internal sealed partial class CodeValues
{
    // No secret alone, but one behind the name of a password or a key, and behind Basic and Bearer.
    internal const string Sample = "bWU6VHVsaXAtNDgyMS1yYWlu";
    // Stands on both sides of a number in a text. The number leads to the values in this place.
    private const char Mark = '\u0001';
    // One text can join many values. Above this number they are not told apart.
    private const int MaxSamples = 20;
    // No useful expression has as many calls inside of each other, or needs as many steps. Rather hide too much then.
    private const int MaxDepth = 16, MaxSteps = 250_000;
    // Between the settings of a connection string, the parameters of an address and the properties in JSON.
    private static readonly char[] Separators = [';', '&', '?', ','];
    // The text in these is a name or a format.
    private static readonly WordSet Names = new("Item GetEncoding ToString SelectToken GetValue Field GetEnvironmentVariable");
    private readonly Expression _code;
    // The texts of the expression are the values. Otherwise they are the variables that the caller knows.
    private readonly bool _texts;
    private readonly int[] _values;
    // The bracket around each token that gives a value of its own, such as the one of a call, how many of them are around it, and
    // which argument in it has the token.
    private readonly int[] _outer, _depth, _argument;
    // Brackets with named arguments or properties, as in Connect(password:=code) or New Login With {.Password = code}.
    private readonly HashSet<int> _named = [];
    private readonly List<int[]> _marks = [];
    private readonly Dictionary<(int Start, int End), string> _known = [];
    private readonly HashSet<(int Mark, string Credential)> _found = [];
    // Texts with the values that a call puts into them, and the brackets of these calls.
    private readonly Dictionary<int, string> _filled = [];
    private readonly HashSet<int> _formats = [];
    private readonly Dictionary<int, List<(int Start, int End)>> _arguments = [];

    /// <summary>The texts that the expression builds. A hole stands for each value that is no text.</summary>
    internal IReadOnlyList<Literal> Literals { get; }

    /// <summary>The credentials, each with the places of its values. A place can come more than once.</summary>
    internal IReadOnlyList<(int[] Values, string Credential)> Credentials { get; }

    /// <summary>Finds what the texts in an expression are.</summary>
    internal CodeValues(Expression code) : this(code, [.. Enumerable.Range(0, code.Tokens.Count).Where(i => code.At(i) is { Kind: TokenKind.Text, IsNumber: false } && !IsName(code, i))], true) { }

    /// <summary>Finds what the values at some places are, in the order of the places.</summary>
    internal CodeValues(Expression code, IReadOnlyList<int> values) : this(code, [.. values], false) { }

    private CodeValues(Expression code, int[] values, bool texts)
    {
        (_code, _texts, _outer, _depth, _argument) = (code, texts, new int[code.Tokens.Count], new int[code.Tokens.Count], new int[code.Tokens.Count]);
        ReadBrackets();
        int levels = values.Length == 0 ? 0 : values.Max(value => _depth[value]);
        _values = values;
        if (levels > MaxDepth || (long)code.Tokens.Count * levels > MaxSteps)
        {
            (Literals, Credentials) = (code.Literals, [(values, "password")]);
            return;
        }
        Fill();
        var found = new List<(int[], string)>();
        var literals = new HashSet<Literal>();
        for (int level = 0; level <= levels; level++)
            foreach (bool joined in new[] { false, true })
                if (Read(level, joined) is { } reading)
                    // The text in front of an argument is no name if it has a value itself, as in Connect("Password=" & code, host).
                    literals.UnionWith(reading.Literals.Select(literal => literal.Name?.AsSpan().IndexOfAny(Mark, SecretScanner.Hole) >= 0 ? literal with { Name = null } : literal));
        foreach (var literal in literals) Check(literal, found);
        ReadArguments(found);
        Literals = [.. literals.Select(literal => literal with { Text = Marks().Replace(literal.Text, $"{SecretScanner.Hole}") })];
        Credentials = found;
    }

    // rows(0)("Login") and row.Item("Login") read an entry. An unknown word with a text in brackets can be a variable or a function in
    // Visual Basic, as in Config("Login") and Decode("..."). So its text counts, as it does for a property such as Password.
    private static bool IsName(Expression code, int index)
    {
        int open = code.Enclosing(index);
        if (open < 0 || open != index - 1 || code.After(open) != index + 2) return false;
        Token owner = code.At(open - 1);
        return code.At(open).Is("[") || !code.CSharp && owner.Is(")") || owner is { Kind: TokenKind.Word, Member: true } && Names.Contains(owner.Value, csharp: false);
    }

    // A bracket around a joined text is only a group. Every other one gives a value of its own, also a condition.
    private void ReadBrackets()
    {
        var own = new bool[_code.Tokens.Count];
        for (int i = 0; i < own.Length; i++)
            if (_code.Tokens[i] is { IsOpen: true }) own[i] |= !_code.IsGroup(i);
            else if (_code.Tokens[i] is { Kind: TokenKind.Symbol, IsClose: false } token && !token.Is(".") && !IsJoin(token) && _code.Enclosing(i) is >= 0 and var around)
            {
                own[around] = true;
                // A colon also separates the results of a condition.
                if (token.Is(":=") || token.Is("=") || _code.CSharp && token.Is(":") && (_code.At(i - 2).Is(",") || around == i - 2)) _named.Add(around);
            }
        for (int i = 0; i < own.Length; i++)
            (_outer[i], _depth[i], _argument[i]) = _code.Enclosing(i) is not (>= 0 and var around) ? (-1, 0, 0)
                : own[around] ? (around, _depth[around] + 1, _code.Argument(i)) : (_outer[around], _depth[around], _argument[around]);
    }

    private bool IsJoin(Token token) => token.Is("+") || token.Is("&") && !_code.CSharp;

    // The same code with a mark for each value. What is inside of more brackets than level counts as one value.
    // joined: Whether the arguments of a call are one text, as in String.Concat("Password=", code) or builder.Append("Password=").Append(code).
    // Null if no call has several.
    private Expression? Read(int level, bool joined)
    {
        bool any = !joined;
        var calls = new HashSet<int>();
        int last = 0;
        foreach (int value in _values)
        {
            if (value < last || _depth[value] <= level) continue;
            int open = _outer[value];
            while (_depth[open] > level) open = _outer[open];
            calls.Add(open);
            last = _code.After(open);
        }
        var join = new Token(TokenKind.Symbol, _code.CSharp ? "+" : "&");
        var tokens = new List<Token>();
        for (int i = 0; i < _code.Tokens.Count; i++)
        {
            var token = _code.Tokens[i];
            if (calls.Contains(i))
            {
                tokens.Add(new(TokenKind.Text, Marked(i, _code.After(i))));
                i = _code.After(i) - 1;
            }
            // Most numbers are a place or a length, as in text.Substring(4, 16).
            else if (joined && token.IsNumber) tokens.Add(new(TokenKind.Text, $"{SecretScanner.Hole}"));
            else if (token.Kind == TokenKind.Text) tokens.Add(_filled.TryGetValue(i, out string? text) ? new(TokenKind.Text, text) : token);
            else if (!_texts && Array.BinarySearch(_values, i) >= 0) tokens.Add(new(TokenKind.Text, Marked(i, i + 1)));
            else if (joined && token.IsClose && _code.At(i + 1).Is(".") && _code.At(i + 2).Kind == TokenKind.Word && _code.At(i + 3).Is("("))
            {
                tokens.Add(join);
                i += 3;
                any = true;
            }
            else if (joined && token.Is(",") && IsList(_code.Enclosing(i)))
            {
                tokens.Add(join);
                any = true;
                // A value ends in front of the next setting, as in Connect("Password=" & code, "Server=" & host).
                if (_code.At(i - 1).Kind != TokenKind.Text && _code.At(i + 1) is { Kind: TokenKind.Text } next && Setting().IsMatch(next.Value))
                    tokens.AddRange([new(TokenKind.Text, ";"), join]);
            }
            else tokens.Add(token);
        }
        return any ? Expression.Of(tokens, _code.CSharp) : null;
    }

    // If(live, first, second) returns one of its texts, and a format already has the values.
    private bool IsList(int open) => open >= 0 && !_formats.Contains(open) && !_named.Contains(open) && !Vocabulary.PassThrough.Contains(_code.At(open - 1).Value ?? "", _code.CSharp);

    private string Marked(int start, int end)
    {
        if (_known.TryGetValue((start, end), out string? mark)) return mark;
        if (Between(start, end) is not { Length: > 0 } values) mark = $"{SecretScanner.Hole}";
        else
        {
            mark = $"{Mark}{_marks.Count}{Mark}";
            _marks.Add(values);
        }
        return _known[(start, end)] = mark;
    }

    private int[] Between(int start, int end)
    {
        int first = Array.BinarySearch(_values, start), next = Array.BinarySearch(_values, end);
        return _values[(first < 0 ? ~first : first)..(next < 0 ? ~next : next)];
    }

    // String.Format("Password={0}", code) and "Password=[P]".Replace("[P]", code) put the values into a text.
    private void Fill()
    {
        for (int i = 0; i < _code.Tokens.Count; i++)
        {
            if (_code.Tokens[i] is not { Kind: TokenKind.Text, IsNumber: false } token) continue;
            // Code can write any sign. No other mark may stay.
            string text = token.Value.Replace(Mark, ' ');
            if (Placeholder().IsMatch(text) && _outer[i] is >= 0 and var call) text = Format(text, i, call);
            var parts = new List<(string Name, string Value)>();
            for (int next = i + 1; _code.At(next).Is(".") && _code.IsWord(next + 1, "Replace") && _code.At(next + 2).IsOpen; next = _code.After(next + 2))
                if (_code.Arguments(next + 2).Take(3).ToArray() is { Length: > 1 } arguments && Alone(arguments[0]) is { Length: > 0 } name && parts.Count < MaxSamples)
                    parts.Add((name, Value(arguments[1])));
            if (parts.Count > 0)
                text = Put(text, new(string.Join('|', parts.Select(part => Regex.Escape(part.Name))), RegexOptions.CultureInvariant), match => parts.First(part => part.Name == match.Value).Value);
            if (!ReferenceEquals(text, token.Value)) _filled[i] = text;
        }
    }

    private string Format(string text, int index, int call)
    {
        // A format can have several parts, and a culture can stand in front of it. Named arguments can stand in any order.
        var arguments = Arguments(call);
        bool named = _named.Contains(call);
        int first = _argument[index] + 1;
        if (first >= arguments.Count && !named) return text;
        _formats.Add(call);
        var values = arguments;
        // String.Format("Password={0}", New Object() {code}) has the values in a list.
        if (!named && first == arguments.Count - 1 && _code.At(arguments[first].End - 1).Is("}") && _code.Open(arguments[first].End - 1) is >= 0 and var list)
            (values, first) = (Arguments(list), 0);
        // Any value can stand in a place without an argument, such as the ones of an array in a variable.
        return Put(text, Placeholder(), match => !named && int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out int number) && number < values.Count - first
            ? Value(values[first + number]) : Marked(call + 1, arguments[^1].End));
    }

    // Each bracket is read once. A call can have thousands of texts.
    private List<(int Start, int End)> Arguments(int open) => _arguments.TryGetValue(open, out var known) ? known : _arguments[open] = [.. _code.Arguments(open)];

    private string Value((int Start, int End) argument) => Alone(argument) ?? Marked(argument.Start, argument.End);

    // The text of an argument that is nothing else. A long one could fill many places.
    private string? Alone((int Start, int End) argument) =>
        argument.End == argument.Start + 1 && _code.At(argument.Start) is { Kind: TokenKind.Text, Value.Length: < 100 } token ? token.Value.Replace(Mark, ' ') : null;

    // A text with more characters than the scanner reads counts as a credential in any case.
    private static string Put(string text, Regex places, Func<Match, string> value)
    {
        var result = new StringBuilder();
        int end = 0;
        for (var match = places.Match(text); match.Success && result.Length <= SecretScanner.MaxText; match = match.NextMatch())
        {
            result.Append(text, end, match.Index - end).Append(value(match));
            end = match.Index + match.Length;
        }
        return result.Append(text, end, text.Length - end).ToString();
    }

    private void Check(Literal literal, List<(int[], string)> found)
    {
        foreach (string text in literal.Text.Split(SecretScanner.Hole))
        {
            // Every second part is the number of a mark.
            string[] parts = text.Split(Mark);
            if (parts.Length < 3 || Secret(Join(0, parts.Length, Sample)) is not { } all) continue;
            bool known = Secret(Join(0, parts.Length, "")) != null;
            for (int i = 1; i < parts.Length; i += 2)
                if ((parts.Length > 2 * MaxSamples ? all : Secret(Around(i, known))) is { } secret && int.Parse(parts[i], CultureInfo.InvariantCulture) is var mark && _found.Add((mark, secret)))
                    found.Add((_marks[mark], secret));

            string Join(int start, int end, string sample) => string.Concat(parts[start..end].Select((part, i) => (start + i) % 2 == 0 ? part : sample));
            string? Secret(string joined) => SafeText.Secret(joined, names: literal.Name);

            // known: The text has a secret of its own, as in "Server=" & host & ";Password=...". Then only the setting with this value counts.
            string Around(int index, bool known)
            {
                string before = Join(0, index, ""), after = Join(index + 1, parts.Length, "");
                if (known) (before, after) = (before[(before.LastIndexOfAny(Separators) + 1)..], after.IndexOfAny(Separators) is >= 0 and var end ? after[..end] : after);
                return before + Sample + after;
            }
        }
    }

    // A text can name the argument behind it, as in {"-Password", code}. In a list of texts, such as the names of columns, only an
    // option like that does.
    private void ReadArguments(List<(int[], string)> found)
    {
        if (_values.Length == 0) return;
        for (int i = 2; i < _code.Tokens.Count - 1; i++)
        {
            if (!_code.Tokens[i].Is(",") || _formats.Contains(_code.Enclosing(i)) || _code.At(i - 1) is not { Kind: TokenKind.Text, IsNumber: false } name || !_code.At(i - 2).Is(",") && _code.Enclosing(i) != i - 2) continue;
            if (_texts && name.Value is not ['-' or '/' or '@', ..] || SafeText.Secret(Sample, names: name.Value) is not { } secret) continue;
            int end = i + 1;
            while (end < _code.Tokens.Count && !(_code.Tokens[end].Is(",") || _code.Tokens[end].IsClose)) end = _code.Tokens[end].IsOpen ? _code.After(end) : end + 1;
            if (Between(i + 1, end) is { Length: > 0 } values) found.Add((values, secret));
        }
    }

    // {0} or {1,10:N2} in a format. The number is read only once, however long it is.
    [GeneratedRegex(@"\{((?>[0-9]+))[^{}]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\A\s*[A-Za-z_][\w .-]*[:=]")]
    private static partial Regex Setting();

    [GeneratedRegex("\u0001[0-9]+\u0001")]
    private static partial Regex Marks();
}
