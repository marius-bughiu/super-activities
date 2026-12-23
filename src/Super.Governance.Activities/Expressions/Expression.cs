using System.Text;
using Super.Shared;

namespace Super.Governance.Activities;

// Text joins a literal with its neighbors. A hole replaces each value that is not constant, and
// Dynamic says that part of the text comes from a variable, argument or call. Name is the
// property, key or parameter that receives the text inside the expression. IsValue means that
// the text can become the value of the whole expression.
internal readonly record struct Literal(string Text, bool Dynamic = false, string? Name = null, bool IsValue = true);

// "Server=" & host & ";Password=x" reads as one literal, Server=<hole>;Password=x. A check sees
// the whole text and knows which parts are only available at run time.
internal sealed class Expression
{
    // Functions that build text from their arguments, and functions that return one unchanged.
    private static readonly HashSet<string> Builders = new(StringComparer.OrdinalIgnoreCase)
        { "Format", "Concat", "Join", "Replace", "Insert", "Append", "AppendFormat", "AppendLine" };
    private static readonly HashSet<string> PassThrough = new(StringComparer.OrdinalIgnoreCase)
        { "If", "IIf", "CStr", "CObj", "CType", "DirectCast", "Trim" };
    // The result is a number, a date or a Boolean, whatever text goes in.
    private static readonly HashSet<string> Conversions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CInt", "CLng", "CShort", "CDbl", "CSng", "CDec", "CBool", "CDate", "CByte", "CSByte", "CUInt", "CULng", "CUShort",
        "ToInt16", "ToInt32", "ToInt64", "ToUInt16", "ToUInt32", "ToUInt64", "ToByte", "ToSByte", "ToSingle", "ToDouble",
        "ToDecimal", "ToBoolean", "ToDateTime", "Fix", "Int", "Len", "Val", "InStr", "Asc", "AscW", "IsNumeric", "IsNothing", "IsDBNull",
    };
    // Types that hold no text. Integer.Parse(x), New Guid(x), CType(x, Integer) and (int)x convert to them.
    private static readonly HashSet<string> Numbers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Integer", "Int", "Int16", "Int32", "Int64", "Short", "Long", "Byte", "SByte", "UInteger", "UInt", "UInt16", "UInt32", "UInt64",
        "UShort", "ULong", "Single", "Float", "Double", "Decimal", "Boolean", "Bool", "Date", "DateTime", "DateTimeOffset",
        "DateOnly", "TimeOnly", "TimeSpan", "Guid",
    };

    private readonly bool _csharp;
    private readonly Func<string, bool?> _declares;
    // Names that code declares, true for a variable and false for a constant. In VB a variable can
    // have the name of a type or function, as in Dim path = "...".
    private readonly Dictionary<string, bool> _locals;
    private readonly List<Literal> _literals = [];
    // Index of the other bracket of a pair, or -1.
    private readonly int[] _partners;
    // The members from this index on end in a length or a count, so only a number remains.
    private readonly bool[] _measured;

    internal bool CSharp => _csharp;
    internal IReadOnlyList<Token> Tokens { get; }
    internal IReadOnlyList<string> Comments { get; } = [];
    internal IReadOnlyList<Literal> Literals => _literals;

    // declares returns true for a declared name that can hold text, false for one that cannot and
    // null for any other word.
    internal Expression(string source, bool csharp, Func<string, bool?>? declares = null)
    {
        (_csharp, _declares) = (csharp, declares ?? (static _ => null));
        var tokens = TokenReader.Read(source.Length > SecretScanner.MaxText ? source[..SecretScanner.MaxText] : source, csharp);
        Tokens = tokens.Where(token => token.Kind != TokenKind.Comment).ToArray();
        Comments = tokens.Where(token => token.Kind == TokenKind.Comment).Select(token => token.Value).ToArray();
        (_partners, _measured) = (new int[Tokens.Count], new bool[Tokens.Count + 1]);
        _locals = new(csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Tokens.Count; i++)
            if (Tokens[i] is not { Kind: TokenKind.Word, Member: false } name)
                continue;
            else if (IsWord(csharp ? i - 2 : i - 1, "Const", "const"))
                _locals[name.Value] = false;
            else if (!csharp && (IsWord(i - 1, "Dim", "Each", "From", "Using") || IsWord(i + 1, "As")))
                _locals.TryAdd(name.Value, true);
        ReadChains();
        ReadLiterals();
    }

    private Expression(string literal)
    {
        (_declares, _locals) = (static _ => null, []);
        Tokens = [new(TokenKind.Text, literal)];
        (_partners, _measured) = ([-1], [false, false]);
        _literals.Add(new(literal));
    }

    internal static Expression FromLiteral(string text) => new(text);

    // The value depends on text from a variable, an argument or an unknown function.
    internal bool IsDynamic { get; private set; }

    internal bool IsReference(int index)
    {
        var token = At(index);
        if (token.Kind != TokenKind.Word || token.Member || _measured[index + 1])
            return false;
        if (_locals.TryGetValue(token.Value, out bool variable))
            return variable;
        if (_declares(token.Value) is { } text)
            return text;
        // An initializer or a named argument gives a name to a value and does not read one.
        Token previous = At(index - 1), next = At(index + 1);
        return !Vocabulary.IsKnown(token.Value, _csharp) && !next.Is(":=")
            && !(_csharp && (next.Is("=") || next.Is(":") && (previous.Is("(") || previous.Is(","))));
    }

    // The single variable or argument that the expression names, if it is nothing else.
    internal string? Variable => Tokens.Count == 1 && IsReference(0) ? Tokens[0].Value : null;

    internal Token At(int index) => index >= 0 && index < Tokens.Count ? Tokens[index] : default;

    // VB ignores the case of a name.
    internal bool IsWord(int index, params string[] names) => At(index) is { Kind: TokenKind.Word } token
        && names.Contains(token.Value, _csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    // Index after the bracket that closes the one at open, and index of the bracket that opens
    // the one at close.
    internal int After(int open) => _partners[open] < 0 ? Tokens.Count : _partners[open] + 1;
    internal int Open(int close) => _partners[close];

    // A bracket around a value, unlike one with the arguments of a call or an index.
    internal bool IsGroup(int open) => At(open).Is("(") && At(open - 1) is var previous && (previous.Kind == TokenKind.Word
        ? !previous.Member && Vocabulary.IsOperator(previous.Value, _csharp) : previous.Kind != TokenKind.Text && !previous.IsClose);

    // The bracket that closes a C# cast, such as (string)row["Id"].
    internal bool IsCast(int close) => _csharp && At(close).Is(")") && Open(close) == close - 2 && IsGroup(close - 2)
        && Vocabulary.IsKnown(At(close - 1).Value, _csharp);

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
        for (int i = 0; i < Tokens.Count; i++)
            if (Tokens[i].IsOpen)
                open.Push(i);
            else if (Tokens[i].IsClose && open.TryPop(out int start))
                (_partners[start], _partners[i]) = (i, start);
        for (int i = Tokens.Count - 1; i >= 0; i--)
            _measured[i] = Tokens[i].Is(".") && At(i + 1).Kind == TokenKind.Word
                ? IsWord(i + 1, "Length", "Count") || _measured[i + 2]
                : (Tokens[i].Is("(") || Tokens[i].Is("[")) && _measured[After(i)];
    }

    // State of one pair of brackets: the argument that is being read and its current operand.
    private sealed class Level
    {
        internal string Call = "", Separator = "";
        internal bool Group, Value, AnyDynamic, HasText, Dynamic, Known, PartDynamic, Number;
        internal int Open, Argument, Chains, FirstLiteral;
        internal string? Outer, Name, Key, Target, Part;
        internal readonly StringBuilder Text = new();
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
                (level.Part, level.Known) = (level.Part + token.Value, true);
            else if (token.Kind == TokenKind.Word)
            {
                (level.PartDynamic, level.Known) = (level.PartDynamic | IsReference(i), true);
                // "Dim password As String" declares the name before its type.
                if (At(i - 1) is not { Kind: TokenKind.Word, Value: "As" } && token.Value != "As")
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
        bool same = group || PassThrough.Contains(call);
        return new()
        {
            Open = index,
            Call = call,
            Group = group,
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
                parent.Part += level.Text;
            parent.PartDynamic |= level.Dynamic && !number;
            // (int)row["Id"] converts the operand that follows.
            parent.Number |= IsCast(index) && Numbers.Contains(At(index - 1).Value);
            return;
        }
        string? key = level.Argument == 0 && level.Chains == 0 && level.Part is { } text && !level.PartDynamic ? text : null;
        EndText(level, "");
        if (Builders.Contains(level.Call) && level.AnyDynamic)
            for (int i = level.FirstLiteral; i < _literals.Count; i++)
                _literals[i] = _literals[i] with { Dynamic = true };
        parent.PartDynamic |= level.AnyDynamic && !number && !Converts(level, index);
        // headers("Authorization") = "..." names the value by its key.
        parent.Target = key ?? parent.Target;
    }

    private bool Converts(Level level, int close) => level.Call switch
    {
        "" => false,
        "Parse" or "ParseExact" or "TryParse" or "TryParseExact" => Numbers.Contains(At(level.Open - 3).Value),
        "CType" or "DirectCast" or "TryCast" => Numbers.Contains(At(close - 1).Value),
        var call => Conversions.Contains(call) || Numbers.Contains(call) && IsWord(Start(level.Open), "New", "new"),
    };

    private static void EndOperand(Level level)
    {
        level.PartDynamic &= !level.Number;
        if (level.Part is not null)
            level.Text.Append(level.Part);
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
        if (level.HasText)
        {
            string text = level.Text.ToString();
            string? name = level.Name ?? (level.Argument != 1 ? null
                : level.Call == "NetworkCredential" ? "password" : level.Key) ?? level.Outer;
            _literals.Add(new(text, level.Dynamic, name, level.Value && level.Name is null && !compares));
            if (level.Argument == 0 && separator == "," && !level.Dynamic)
                level.Key = text;
        }
        // A colon names a C# argument, but it also separates the two results of a condition.
        bool names = compares || separator == ":=" || separator == ":" && level.Separator is "" or ",";
        level.Name = names ? level.Target ?? "" : null;
        level.AnyDynamic |= level.Dynamic;
        level.Argument += separator == "," ? 1 : 0;
        if (separator is ";" or "\n")
            (level.Argument, level.Key) = (0, null);
        level.Chains++;
        level.Text.Clear();
        (level.HasText, level.Dynamic, level.Target, level.Separator) = (false, false, null, separator);
    }
}
