using System.Text;

namespace Super.Shared;

// Text joins a literal with its neighbors. A hole replaces each value that is not constant, and
// Dynamic says that part of the text comes from a variable, argument or call. Name is the
// property, key or parameter that receives the text inside the expression. IsValue means that
// the text can become the value of the whole expression. Position is where the first part starts in the source.
internal readonly record struct Literal(string Text, bool Dynamic = false, string? Name = null, bool IsValue = true, int Position = 0);

// "Server=" & host & ";Password=x" reads as one literal, Server=<hole>;Password=x. A check sees
// the whole text and knows which parts are only available at run time.
internal sealed class Expression
{
    private const int MaxTypeArguments = 64;
    // No useful expression has as many parts. A long text is only one of them.
    private const int MaxTokens = 50_000;
    private readonly bool _csharp;
    private readonly Func<string, bool?> _declares;
    private readonly Func<string, string?> _typeOf;
    // Names that the code declares. In VB a variable can have the name of a type or function, as in Dim path = "...".
    private readonly Dictionary<string, Local> _locals;
    private readonly List<Literal> _literals = [];
    // Index of the other bracket of a pair, and of the bracket that opens around a token, or -1.
    // The last one counts the commas between that bracket and the token.
    private readonly int[] _partners, _parents, _arguments;
    // The members from this index on end in a length or a count, so only a number remains.
    private readonly bool[] _measured;

    internal bool CSharp => _csharp;
    internal IReadOnlyList<Token> Tokens { get; }
    internal IReadOnlyList<Token> CommentTokens { get; } = [];
    internal IEnumerable<string> Comments => CommentTokens.Select(token => token.Value);
    internal IReadOnlyList<Literal> Literals => _literals;

    // Variable is false for a constant and for a type that holds no text. Type is the full name if it matters here.
    private readonly record struct Local(bool Variable, string? Type);

    // declares returns true for a declared name that can hold text, false for one that cannot and
    // null for any other word. typeOf returns the full type name of such a name.
    internal Expression(string source, bool csharp, Func<string, bool?>? declares = null, Func<string, string?>? typeOf = null)
        : this(TokenReader.Read(source.Length > SecretScanner.MaxText ? source[..SecretScanner.MaxText] : source, csharp), csharp, declares, typeOf) { }

    private Expression(IReadOnlyList<Token> tokens, bool csharp, Func<string, bool?>? declares, Func<string, string?>? typeOf)
    {
        (_csharp, _declares, _typeOf) = (csharp, declares ?? (static _ => null), typeOf ?? (static _ => null));
        Tokens = tokens.Where(token => token.Kind != TokenKind.Comment).ToArray();
        CommentTokens = tokens.Where(token => token.Kind == TokenKind.Comment).ToArray();
        (_partners, _parents, _arguments, _measured) = (new int[Tokens.Count], new int[Tokens.Count], new int[Tokens.Count], new bool[Tokens.Count + 1]);
        _locals = new(csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        ReadChains();
        ReadDeclarations();
        ReadLiterals();
    }

    private Expression(string literal)
    {
        (_declares, _typeOf, _locals) = (static _ => null, static _ => null, []);
        Tokens = [new(TokenKind.Text, literal)];
        (_partners, _parents, _arguments, _measured) = ([-1], [-1], [0], [false, false]);
        _literals.Add(new(literal));
    }

    internal static Expression FromLiteral(string text) => new(text);

    // Reads code of any length. IsComplete is false if it has too many parts, so the values behind them are missing.
    internal static Expression Whole(string source, bool csharp, int maxTokens = MaxTokens)
    {
        var tokens = TokenReader.Read(source, csharp, maxTokens, out bool complete);
        return new(tokens, csharp, null, null) { IsComplete = complete };
    }

    // Reads code that is already split, such as the tokens of another expression with a text in the place of a value.
    internal static Expression Of(IReadOnlyList<Token> tokens, bool csharp) => new(tokens, csharp, null, null);

    internal bool IsComplete { get; private init; } = true;

    // The value depends on text from a variable, an argument or an unknown function.
    internal bool IsDynamic { get; private set; }

    // A word that can read a value, whatever it names.
    internal bool IsRead(int index)
    {
        var token = At(index);
        if (token.Kind != TokenKind.Word || token.Member || _measured[index + 1])
            return false;
        // A named argument, an initializer or an assignment gives a value to a name and does not read it.
        // The name can be that of a variable, as in Connect(password:=password).
        Token previous = At(index - 1), next = At(index + 1);
        return !next.Is(":=") && !(_csharp && (next.Is("=") || next.Is(":") && (previous.Is("(") || previous.Is(","))));
    }

    internal bool IsReference(int index)
    {
        if (!IsRead(index))
            return false;
        var token = Tokens[index];
        if (_locals.TryGetValue(token.Value, out var local))
            return local.Variable;
        if (_declares(token.Value) is { } text)
            return text;
        // Without a declaration, an underscore in C# discards a value.
        return token.Value != "_" && !Vocabulary.Known.Contains(token.Value, _csharp);
    }

    // Full type name of a declared name, or null if it is unknown. The code can declare a name of the workflow again.
    internal string? TypeOf(string name) => _locals.TryGetValue(name, out var local) ? local.Type : _typeOf(name);

    // A call that reads a file, the environment or another source, as in File.ReadAllText("command.txt").
    internal bool IsExternal(int index) => At(index) is { Kind: TokenKind.Word, Member: true } member
        && !_measured[index + 1] && Vocabulary.External.Contains(member.Value, _csharp);

    // The single variable or argument that the expression names, if it is nothing else.
    internal string? Variable => Tokens.Count == 1 && IsReference(0) ? Tokens[0].Value : null;

    internal Token At(int index) => index >= 0 && index < Tokens.Count ? Tokens[index] : default;

    // VB ignores the case of a name.
    internal bool IsWord(int index, params string[] names) => At(index) is { Kind: TokenKind.Word } token
        && names.Contains(token.Value, _csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    internal bool IsNothing(int index) => _csharp ? IsWord(index, "null", "default") : IsWord(index, "Nothing");

    // Index after the bracket that closes the one at open, and index of the bracket that opens
    // the one at close.
    internal int After(int open) => _partners[open] < 0 ? Tokens.Count : _partners[open] + 1;
    internal int Open(int close) => _partners[close];

    // The bracket that opens around a token, or -1.
    internal int Enclosing(int index) => index >= 0 && index < Tokens.Count ? _parents[index] : -1;

    // Position of the argument that a token belongs to, in the bracket around it.
    internal int Argument(int index) => _arguments[index];

    // Start and end of each argument in the bracket at open.
    internal IEnumerable<(int Start, int End)> Arguments(int open)
    {
        int start = open + 1, close = _partners[open] < 0 ? Tokens.Count : _partners[open];
        for (int i = start; i < close; i = Tokens[i].IsOpen ? After(i) : i + 1)
            if (Tokens[i].Is(","))
            {
                yield return (start, i);
                start = i + 1;
            }
        yield return (start, close);
    }

    // A bracket around a value, unlike one with the arguments of a call or an index.
    internal bool IsGroup(int open) => At(open).Is("(") && At(open - 1) is var previous && (previous.Kind == TokenKind.Word
        ? !previous.Member && Vocabulary.Operators.Contains(previous.Value, _csharp) : previous.Kind != TokenKind.Text && !previous.IsClose);

    // The bracket that closes a C# cast, such as (string)row["Id"].
    internal bool IsCast(int close) => _csharp && At(close).Is(")") && Open(close) == close - 2 && IsGroup(close - 2)
        && Vocabulary.Known.Contains(At(close - 1).Value, _csharp);

    // First token of the value that ends before end, such as dt in dt.Rows(0).Item("Password").
    internal int Start(int end)
    {
        int start = end - 1;
        while (start > 0)
            if (Tokens[start].IsClose && _partners[start] >= 0)
            {
                start = _partners[start];
                if (IsGroup(start))
                    return start;
                start--;
            }
            else if (Tokens[start - 1].Is(".") && At(start - 2) is { Kind: not TokenKind.None } owner && (owner.Kind != TokenKind.Symbol || owner.IsClose))
                start -= 2;
            else
                break;
        return IsWord(start - 1, "New", "new") ? start - 1 : start;
    }

    private void ReadChains()
    {
        Array.Fill(_partners, -1);
        var open = new Stack<int>();
        var commas = new int[Tokens.Count];
        for (int i = 0; i < Tokens.Count; i++)
        {
            if (Tokens[i].IsClose && open.TryPop(out int start))
                (_partners[start], _partners[i]) = (i, start);
            if (open.TryPeek(out int parent))
                (_parents[i], _arguments[i]) = (parent, Tokens[i].Is(",") ? commas[parent]++ : commas[parent]);
            else
                _parents[i] = -1;
            if (Tokens[i].IsOpen)
                open.Push(i);
        }
        for (int i = Tokens.Count - 1; i >= 0; i--)
            _measured[i] = Tokens[i].Is(".") && At(i + 1).Kind == TokenKind.Word
                ? IsWord(i + 1, "Length", "Count") || _measured[i + 2]
                : (Tokens[i].Is("(") || Tokens[i].Is("[")) && _measured[After(i)];
    }

    // Finds what the code declares. This needs no grammar: in VB a keyword stands next to the name, and in C# a type.
    private void ReadDeclarations()
    {
        // One declaration can list several names. They stand between the same brackets, or outside of any.
        bool constant = false, list = false;
        int around = -1;
        for (int i = 0; i < Tokens.Count; i++)
        {
            if (_csharp ? Tokens[i].Is(";") : Tokens[i].Is("\n") || Tokens[i].Is(":"))
                (constant, list) = (false, false);
            if (Tokens[i] is not { Kind: TokenKind.Word, Member: false } name)
                continue;
            if (IsWord(i, _csharp ? "const" : "Const"))
                constant = true;
            else if (constant && (At(i + 1).Is("=") || !_csharp && IsWord(i + 1, "As")))
                Declare(name.Value, null, constant: true);
            // The end of "For Each row As DataRow In rows" names a type.
            else if (IsParameter(i) || (_csharp ? IsWord(i + 1, "in") || IsWord(i - 1, "let", "into") : IsWord(i + 1, "In") && !IsWord(i - 1, "As")))
                Declare(name.Value, _csharp ? TypeBefore(i) : null);
            else if (_csharp ? TypeBefore(i) is not null && !IsDiscard(i) : IsWord(i - 1, "Dim", "Static", "Each", "From", "Using", "Let") || IsWord(i + 1, "As"))
            {
                Declare(name.Value, _csharp ? TypeBefore(i) : TypeAfter(i));
                // The arguments of a call can declare a name too, as in TryRead(out string text, other).
                if (_csharp ? At(i + 1).Is("=") || At(Enclosing(i)) is { Kind: TokenKind.None } or { Value: "{" } : !IsWord(i - 1, "Each", "From"))
                    (list, around) = (true, Enclosing(i));
            }
            else if (list && At(i - 1).Is(",") && Enclosing(i) == around
                && (!_csharp || (At(i + 1).Is("=") || At(i + 1).Is(",") || At(i + 1).Is(";")) && !IsTypeArgument(i)))
                Declare(name.Value, _csharp ? null : TypeAfter(i));
        }
    }

    // Another block can declare the same name again.
    private void Declare(string name, string? type, bool constant = false)
    {
        bool variable = !constant && !Vocabulary.Numbers.Contains(type ?? "", _csharp);
        type = Vocabulary.TypeName(type ?? "", _csharp);
        if (_locals.TryGetValue(name, out var other))
            (variable, type) = (variable || other.Variable, type == other.Type ? type : null);
        _locals[name] = new(variable, type);
    }

    // Function(path) and Sub(path) in VB, path => and (path, text) => in C#. var (path, text) declares names as well.
    // In a switch these are patterns.
    private bool IsParameter(int index)
    {
        int open = Enclosing(index);
        if (_csharp && At(index + 1).Is("=>"))
            return !IsWord(index, "null", "default") && !IsWord(open - 1, "switch");
        return At(open).Is("(") && (At(index + 1).Is(",") || At(index + 1).Is(")")) && (_csharp
            ? (At(After(open)).Is("=>") && !IsWord(Enclosing(open) - 1, "switch") || IsWord(open - 1, "var")) && !IsTypeArgument(index)
            : IsWord(open - 1, "Function", "Sub"));
    }

    // out string _, is string _ and case string _ give no name to the value. string _ = path does.
    private bool IsDiscard(int index) => Tokens[index].Value == "_" && IsWord(Start(index) - 1, "out", "is", "case", "and", "or", "not");

    // Last word of the type in "path As System.String" or the type of path$, or null for an array and any other type with arguments.
    private string? TypeAfter(int name)
    {
        int keyword = name + 1;
        if (!IsWord(keyword, "As"))
            return At(keyword).Is("(") ? null : Tokens[name].Type;
        int last = IsWord(keyword + 1, "New") ? keyword + 2 : keyword + 1;
        while (At(last + 1).Is(".") && At(last + 2).Kind == TokenKind.Word)
            last += 2;
        return At(last).Kind == TokenKind.Word && !At(last + 1).Is("(") ? At(last).Value : null;
    }

    // The word before a C# name that is its type, as in System.String path, string[] files or List<string> names. An array
    // and a type with arguments give an empty text. Null if the name is not being declared.
    private string? TypeBefore(int index)
    {
        Token type = At(index - 1), next = At(index + 1);
        if (!(next.Is("=") || next.Is(";") || next.Is(",") || next.Is(")") || IsWord(index + 1, "in", "when")) && !(next.Is(":") && type.Kind == TokenKind.Word))
            return null;
        if (type.Kind == TokenKind.Word)
            return Vocabulary.NoTypes.Contains(type.Value, _csharp) || Vocabulary.NoTypes.Contains(Tokens[index].Value, _csharp) ? null : type.Value;
        // string? path = "..." has no colon, unlike ready ? first : second.
        if (type.Is("?"))
            return At(index - 2) is { Kind: TokenKind.Word } nullable ? nullable.Value : At(index - 2).Is("]") || At(index - 2).Is(">") ? "" : null;
        if (type.Is("]"))
            return Open(index - 1) >= 0 && At(Open(index - 1) - 1).Kind == TokenKind.Word
                && Enumerable.Range(Open(index - 1) + 1, index - 2 - Open(index - 1)).All(i => Tokens[i].Is(",")) ? "" : null;
        return type.Is(">") && !next.Is(",") && !next.Is(")") && EndsTypeArguments(index - 1) ? "" : null;
    }

    // Tells List<string> names from count > limit. The word at index stands behind the bracket, or inside for IsTypeArgument.
    private bool EndsTypeArguments(int close) => TypeArguments(close, depth: 0);
    private bool IsTypeArgument(int index) => TypeArguments(index - 1, depth: 1);

    private bool TypeArguments(int last, int depth)
    {
        for (int i = last; i > 0 && last - i < MaxTypeArguments; i--)
            if (Tokens[i].Is(">"))
                depth++;
            else if (Tokens[i].Is("<") && --depth == 0)
                return Tokens[i - 1].Kind == TokenKind.Word;
            else if (Tokens[i] is not ({ Kind: TokenKind.Word } or { Kind: TokenKind.Symbol, Value: "<" or "," or "." or "[" or "]" or "?" }))
                return false;
        return false;
    }

    // State of one pair of brackets: the argument that is being read and its current operand.
    private sealed class Level
    {
        internal string Call = "", Separator = "";
        // Chooses says that the bracket returns one of its texts, like If(...) and the arms of a C# switch.
        // Compared says that Name is the other side of a comparison.
        internal bool Group, Chooses, Value, AnyDynamic, HasText, Dynamic, Known, PartDynamic, Number, Type, Compared;
        internal int Open, Argument, Chains, FirstLiteral;
        // Where the first literal of the text starts.
        internal int? Position;
        // Assigned receives the result of a condition, whatever names the condition itself contains.
        internal string? Outer, Name, Assigned, Key, Target;
        // Text can take over the content of Part and the bracket around it that of Text. A text inside many brackets is not copied for each.
        internal StringBuilder? Part;
        internal StringBuilder Text = new();
    }

    private void ReadLiterals()
    {
        var levels = new Stack<Level>();
        levels.Push(new() { Value = true });
        for (int i = 0; i < Tokens.Count; i++)
        {
            var token = Tokens[i];
            var level = levels.Peek();
            if (token.Kind == TokenKind.Text)
                (level.Part, level.Known, level.Position) = ((level.Part ?? new()).Append(token.Value), true, level.Position ?? token.Position);
            else if (token.Kind == TokenKind.Word)
            {
                (level.PartDynamic, level.Known) = (level.PartDynamic | IsReference(i) | IsExternal(i), true);
                // "Dim password As System.String" declares the name before its type.
                level.Type = !_csharp && (IsWord(i - 1, "As") || IsWord(i, "As") || level.Type && token.Member);
                if (!level.Type)
                    level.Target = token.Value;
            }
            else if (token.IsOpen)
                levels.Push(Open(level, i));
            else if (token.IsClose)
            {
                if (levels.Count > 1)
                    Close(levels.Pop(), levels.Peek(), i);
            }
            else if (token.Is("+") || token.Is("&") && !_csharp)
                EndOperand(level);
            else if (token.Kind == TokenKind.Symbol && !token.Is("."))
                EndText(level, token.Value);
        }
        while (levels.Count > 1)
            Close(levels.Pop(), levels.Peek(), Tokens.Count);
        EndText(levels.Peek(), "");
        IsDynamic = levels.Peek().AnyDynamic;
    }

    private Level Open(Level parent, int index)
    {
        Token previous = At(index - 1);
        bool group = IsGroup(index);
        string call = previous.Kind == TokenKind.Word && !group ? previous.Value : "";
        bool chooses = Vocabulary.PassThrough.Contains(call, _csharp) || _csharp && call == "switch" && At(index).Is("{");
        bool same = group || chooses;
        return new()
        {
            Open = index,
            Call = call,
            Group = group,
            Chooses = chooses,
            Outer = same ? parent.Name ?? parent.Outer : null,
            Value = same && parent.Value && parent.Name is null,
            FirstLiteral = _literals.Count,
        };
    }

    private void Close(Level level, Level parent, int index)
    {
        parent.Known = true;
        bool number = _measured[Math.Min(index + 1, Tokens.Count)];
        if (level.Group && level.Chains == 0)
        {
            EndOperand(level);
            if (level.HasText)
                (parent.Part, parent.Position) = (parent.Part?.Append(level.Text) ?? level.Text, parent.Position ?? level.Position);
            parent.PartDynamic |= level.Dynamic && !number;
            // (int)row["Id"] converts the operand that follows.
            parent.Number |= IsCast(index) && IsNumber(index - 1);
            return;
        }
        string? key = level.Argument == 0 && level.Chains == 0 && level.Part is { } text && !level.PartDynamic ? text.ToString() : null;
        EndText(level, "");
        if (Vocabulary.Builders.Contains(level.Call, _csharp) && level.AnyDynamic)
            for (int i = level.FirstLiteral; i < _literals.Count; i++)
                _literals[i] = _literals[i] with { Dynamic = true };
        parent.PartDynamic |= level.AnyDynamic && !number && !Converts(level, index);
        // headers("Authorization") = "..." names the value by its key.
        parent.Target = key ?? parent.Target;
    }

    private bool Converts(Level level, int close)
    {
        int call = level.Open - 1;
        if (level.Call.Length == 0)
            return false;
        if (IsWord(call, "Parse", "ParseExact", "TryParse", "TryParseExact"))
            return IsNumber(call - 2);
        if (IsWord(call, "CType", "DirectCast", "TryCast"))
            return IsNumber(close - 1);
        return Vocabulary.Conversions.Contains(level.Call, _csharp) || IsNumber(call) && IsWord(Start(level.Open), "New", "new");
    }

    private bool IsNumber(int index) => At(index) is { Kind: TokenKind.Word } type && Vocabulary.Numbers.Contains(type.Value, _csharp);

    private static void EndOperand(Level level)
    {
        level.PartDynamic &= !level.Number;
        if (level.Part is not null)
            level.Text = level.Text.Length > 0 ? level.Text.Append(level.Part) : level.Part;
        else if (level.PartDynamic)
            level.Text.Append(SecretScanner.Hole);
        else if (level.Known)
            level.Text.Append('\n'); // vbCrLf and other constants
        level.HasText |= level.Part is not null;
        level.Dynamic |= level.PartDynamic;
        (level.Part, level.PartDynamic, level.Known, level.Number) = (null, false, false, false);
    }

    private void EndText(Level level, string separator)
    {
        EndOperand(level);
        bool compares = separator is "=" or "==" or "!=" or "<>" or "<" or ">" or "<=" or ">=";
        // Text in front of these signs belongs to a condition or a pattern, so nothing receives it.
        bool condition = compares || separator is "?" or "&&" or "||" or "=>";
        if (level.HasText)
        {
            string text = level.Text.ToString();
            string? name = condition && !level.Compared ? null : level.Name ?? (level.Argument != 1 || level.Chooses ? null
                : IsWord(level.Open - 1, "NetworkCredential") ? "password" : level.Key) ?? level.Outer;
            _literals.Add(new(text, level.Dynamic, name, level.Value && level.Name is null && !condition, level.Position ?? 0));
            if (level.Argument == 0 && separator == "," && !level.Dynamic)
                level.Key = text;
        }
        // A colon names a C# argument, but it also separates the two results of a condition.
        bool assigns = separator is "=" or ":=" or "+=" or "&=" or "??=" || separator == ":" && level.Separator is "" or ",";
        if (assigns)
            level.Assigned = level.Target ?? "";
        else if (separator is "," or ";" or "\n" || !_csharp && separator == ":")
            level.Assigned = null;
        level.Name = assigns || compares ? level.Target ?? "" : separator is "?" or ":" or "??" or "=>" ? level.Assigned : null;
        // VB uses one sign for both.
        level.Compared = compares && !(_csharp && separator == "=");
        level.AnyDynamic |= level.Dynamic;
        level.Argument += separator == "," ? 1 : 0;
        if (separator is ";" or "\n")
            (level.Argument, level.Key) = (0, null);
        level.Chains++;
        level.Text.Clear();
        (level.HasText, level.Dynamic, level.Type, level.Target, level.Separator, level.Position) = (false, false, false, null, separator, null);
    }
}
