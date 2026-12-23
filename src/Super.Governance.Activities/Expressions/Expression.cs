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
        "CInt", "CLng", "CShort", "CDbl", "CSng", "CDec", "CBool", "CDate",
        "ToInt16", "ToInt32", "ToInt64", "ToDouble", "ToDecimal", "ToBoolean", "ToDateTime",
    };

    private readonly bool _csharp;
    private readonly Func<string, bool?> _declares;
    private readonly List<Literal> _literals = [];

    internal IReadOnlyList<Token> Tokens { get; }
    internal IReadOnlyList<string> Comments { get; } = [];
    internal IReadOnlyList<Literal> Literals => _literals;

    // declares returns true for a declared name that can hold text, false for one that cannot and
    // null for any other word.
    internal Expression(string source, bool csharp, Func<string, bool?>? declares = null)
    {
        (_csharp, _declares) = (csharp, declares ?? (static _ => null));
        var tokens = TokenReader.Read(source, csharp);
        Tokens = tokens.Where(token => token.Kind != TokenKind.Comment).ToArray();
        Comments = tokens.Where(token => token.Kind == TokenKind.Comment).Select(token => token.Value).ToArray();
        ReadLiterals();
    }

    private Expression(string literal)
    {
        _declares = static _ => null;
        Tokens = [new(TokenKind.Text, literal)];
        _literals.Add(new(literal));
    }

    internal static Expression FromLiteral(string text) => new(text);

    // The value depends on text from a variable, an argument or an unknown function.
    internal bool IsDynamic { get; private set; }

    internal bool IsReference(int index)
    {
        var token = Tokens[index];
        if (token.Kind != TokenKind.Word || token.Member || At(index + 1).Is(".") && At(index + 2).Value is "Length" or "Count")
            return false;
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

    // Index after the bracket that closes the one at open.
    internal int After(int open)
    {
        int depth = 0;
        for (int i = open; i < Tokens.Count; i++)
            if (Tokens[i].IsOpen)
                depth++;
            else if (Tokens[i].IsClose && --depth == 0)
                return i + 1;
        return Tokens.Count;
    }

    // State of one pair of brackets: the argument that is being read and its current operand.
    private sealed class Level
    {
        internal string Call = "", Separator = "";
        internal bool Group, Value, AnyDynamic, HasText, Dynamic, Known, PartDynamic;
        internal int Argument, Chains, FirstLiteral;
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
                    Close(levels.Pop(), levels.Peek());
            }
            else if (token.Is("+") || token.Is("&") && !_csharp)
                EndOperand(level);
            else if (token.Kind == TokenKind.Symbol && !token.Is("."))
                EndText(level, token.Value);
        }
        while (levels.Count > 1)
            Close(levels.Pop(), levels.Peek());
        EndText(levels.Peek(), "");
        IsDynamic = levels.Peek().AnyDynamic;
    }

    private Level Open(Level parent, int index)
    {
        Token previous = At(index - 1);
        string call = previous.Kind == TokenKind.Word ? previous.Value : "";
        bool group = Tokens[index].Is("(") && previous.Kind is TokenKind.None or TokenKind.Symbol && !previous.IsClose;
        bool same = group || PassThrough.Contains(call);
        return new()
        {
            Call = call,
            Group = group,
            Outer = same ? parent.Name ?? parent.Outer : null,
            Value = same && parent.Value && parent.Name is null,
            FirstLiteral = _literals.Count,
        };
    }

    private void Close(Level level, Level parent)
    {
        parent.Known = true;
        if (level.Group && level.Chains == 0)
        {
            EndOperand(level);
            if (level.HasText)
                parent.Part += level.Text;
            parent.PartDynamic |= level.Dynamic;
            return;
        }
        string? key = level.Argument == 0 && level.Chains == 0 && level.Part is { } text && !level.PartDynamic ? text : null;
        EndText(level, "");
        if (Builders.Contains(level.Call) && level.AnyDynamic)
            for (int i = level.FirstLiteral; i < _literals.Count; i++)
                _literals[i] = _literals[i] with { Dynamic = true };
        parent.PartDynamic |= level.AnyDynamic && !Conversions.Contains(level.Call);
        // headers("Authorization") = "..." names the value by its key.
        parent.Target = key ?? parent.Target;
    }

    private static void EndOperand(Level level)
    {
        if (level.Part is not null)
            level.Text.Append(level.Part);
        else if (level.PartDynamic)
            level.Text.Append(SecretScanner.Hole);
        else if (level.Known)
            level.Text.Append('\n'); // vbCrLf and other constants
        level.HasText |= level.Part is not null;
        level.Dynamic |= level.PartDynamic;
        (level.Part, level.PartDynamic, level.Known) = (null, false, false);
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
