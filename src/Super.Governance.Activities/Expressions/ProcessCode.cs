using Super.Shared;

namespace Super.Governance.Activities;

// Finds the program starts and PowerShell scripts in the code of Invoke Code, and the values that decide what runs.
// Of a ProcessStartInfo only FileName and Arguments count, from its constructor, its initializer and assignments.
internal sealed class ProcessCode
{
    private enum Part { Program, Arguments, Line, Script, Other }

    // Receiver is the call or property that gets the tokens. Call tells the calls apart. A variable can hold the ProcessStartInfo
    // or its process. Owner is the position of that variable, or -1, and Call is -1 until Known finds the start.
    private readonly record struct Value(string Receiver, Part Part, int Call, int Owner, int Start, int End);

    // A long chain of variables must not exhaust the stack.
    private const int MaxDepth = 10;
    // These begin another branch, leave the way to the next statement or end a block of VB.
    private static readonly string[] Turns =
        ["else", "elseif", "case", "default", "return", "throw", "exit", "break", "continue", "goto", "End", "Next", "Loop", "Catch", "Finally"];
    private readonly Expression _code;
    private readonly bool _csharp;
    // Variables that only ever hold a ProcessStartInfo which this code creates.
    private readonly HashSet<string> _infos;
    // Variables that the code declares with a value and mentions at most once more, so nothing can change them in between.
    private readonly Dictionary<string, (int Start, int End)> _constants;

    private ProcessCode(Expression code)
    {
        (_code, _csharp) = (code, code.CSharp);
        var comparer = _csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        (_infos, _constants) = (new(comparer), new(comparer));
        var others = new HashSet<string>(comparer);
        var mentions = code.Tokens.Where(token => token is { Kind: TokenKind.Word, Member: false }).ToLookup(token => token.Value, comparer);
        for (int i = 0; i < code.Tokens.Count; i++)
        {
            // Dim info As ProcessStartInfo, or ProcessStartInfo info in C#.
            bool type = code.IsWord(i, "ProcessStartInfo");
            string? declared = !type ? null : _csharp ? Name(i + 1) : code.IsWord(code.Start(i + 1) - 1, "As") ? Name(code.Start(i + 1) - 2) : null;
            if (declared is not null)
                _infos.Add(declared);
            if ((code.At(i).Is("=") || code.At(i).Is("??=")) && (code.IsWord(i - 1, "ProcessStartInfo") ? Name(code.Start(i) - 2) : Name(i - 1)) is { } target)
                (Creates(i + 1) ? _infos : others).Add(target);
            if (code.At(i).Is("=") && IsDeclaration(i) && Target(i) is { } name && mentions[name].Count() <= 2)
                _constants[name] = (i + 1, End(i + 1, inList: true));
        }
        _infos.ExceptWith(others);
    }

    // The call or property that receives a value which is not a literal, or null.
    internal static string? Find(Expression code)
    {
        var reader = new ProcessCode(code);
        return reader.First(reader.Values(), i => code.IsReference(i) && !reader._infos.Contains(code.Tokens[i].Value) || code.IsExternal(i));
    }

    // The call or property that receives an argument of the code. Null if there is none or if the code checks or changes the value.
    // Null also if a variable holds a copy that is not followed, because the code could check it there.
    internal static string? Find(Expression code, string argument)
    {
        var reader = new ProcessCode(code);
        var carriers = new HashSet<string>(reader._constants.Comparer) { argument };
        for (int i = 0; i < code.Tokens.Count; i++)
            if (reader.Assigns(i) && reader.Target(i) is { } name && (carriers.Comparer.Equals(name, argument)
                || Enumerable.Range(i + 1, reader.End(i + 1, inList: true) - i - 1).Any(Carries)))
            {
                if (!reader._constants.ContainsKey(name))
                    return null;
                carriers.Add(name);
            }
        return Enumerable.Range(0, code.Tokens.Count).Any(i => Reads(i) && (code.IsWord(i - 1, "ref", "out") || ValueFlow.Asks(code, i, reader.Assigns) && ValueFlow.IsQuestion(code, i)))
            ? null : reader.First(reader.Known(), Carries);

        bool Reads(int index) => code.IsReference(index) && carriers.Contains(code.Tokens[index].Value);
        bool Carries(int index) => Reads(index) && ValueFlow.Carries(code, index, reader.Assigns);
    }

    // Each program that the code starts with arguments. A script and the command line of Shell have no separate program.
    internal static IEnumerable<(IEnumerable<Expression>? Program, IEnumerable<Expression> Text, bool Script)> Starts(Expression code)
    {
        var reader = new ProcessCode(code);
        foreach (var start in reader.Known().GroupBy(value => value.Call))
        {
            var parts = start.ToDictionary(value => value.Part);
            if ((Read(Part.Script) ?? Read(Part.Line) ?? (parts.ContainsKey(Part.Program) ? Read(Part.Arguments) : null)) is { } text)
                yield return (Read(Part.Program), text, parts.ContainsKey(Part.Script));

            Expression[]? Read(Part part) => parts.TryGetValue(part, out var value) ? [Expression.Of(reader.Expand(value.Start, value.End).ToArray(), code.CSharp)] : null;
        }
    }

    // The values that surely reach a start. The code must set each part of a start once.
    private IEnumerable<Value> Known() => Values().GroupBy(value => (value.Call, value.Part)).Where(group => group.Count() == 1).Select(group => group.First())
        .Select(value => value.Call < 0 && value.Owner >= 0 ? value with { Call = StartOf(value) } : value).Where(value => value.Call >= 0);

    // The position of the variable in Process.Start(info) or process.Start() behind the value, or -1. The start must follow in
    // the same block. Up to there, the code may only use members of the variable. A copy or a call could change them.
    private int StartOf(Value value)
    {
        // In VB, everything behind Then on the same line runs only sometimes.
        for (int i = value.Start; !_csharp && i >= 0 && !_code.At(i).Is("\n"); i--)
            if (_code.IsWord(i, "Then"))
                return -1;
        for (int i = 0; i < _code.Tokens.Count; i++)
        {
            bool isBehind = i >= value.Start;
            // Only the block of With always runs to its end.
            if (isBehind && (_code.At(i).Is("}") && _code.Open(i) < value.Owner || _code.IsWord(i, Turns) && !_code.IsWord(i + 1, "With")))
                return -1;
            // In VB, the type in "Dim process As New Process" looks like the variable.
            if (_code.At(i).Member || !_code.IsWord(i, _code.At(value.Owner).Value) || _code.IsWord(i - 1, "New", "As", "With"))
                continue;
            int next = _code.At(i + 1).Is(".") && _code.IsWord(i + 2, "StartInfo") ? i + 3 : i + 1;
            bool starts = IsStart(i - 1) && _code.At(next).Is(")")
                || _code.At(i + 1).Is(".") && _code.IsWord(i + 2, "Start") && (!_code.At(i + 3).Is("(") || _code.At(i + 4).Is(")"));
            if (starts && isBehind)
                return i;
            if (!starts && !_code.At(next).Is(".") && (isBehind || !_code.At(next).Is("=") && !_code.IsWord(next, "As")))
                return -1;
        }
        return -1;
    }

    private IEnumerable<Value> Values()
    {
        // Subjects of the With blocks around the current statement.
        var blocks = new Stack<(bool Info, int Owner)>();
        for (int i = 0; i < _code.Tokens.Count; i++)
        {
            string word = _code.Tokens[i].Value;
            if (_code.Tokens[i].Kind != TokenKind.Word)
                continue;
            if (!_csharp && _code.IsWord(i, "With") && StartsStatement(i))
                blocks.Push((IsInfo(End(i + 1) - 1) || Creates(i + 1), Variable(End(i + 1) - 1)));
            else if (!_csharp && _code.IsWord(i, "With") && _code.IsWord(i - 1, "End"))
                blocks.TryPop(out _);
            else if (_code.At(i + 1).Is("(") && (_code.IsWord(i, "Shell", "AddScript") || IsStart(i + 1)))
                foreach (var value in Arguments(i + 1, new(word, _code.IsWord(i, "Start") ? Part.Program : _code.IsWord(i, "Shell") ? Part.Line : Part.Script, i, -1, 0, 0)))
                    yield return value;
            else if (IsCreation(i))
            {
                bool called = _code.At(i + 1).Is("(");
                int start = _code.Start(i + 1);
                var info = new Value("ProcessStartInfo", Part.Program, IsStart(start - 1) ? start - 1 : -1, Owner(start), 0, 0);
                foreach (var value in (called ? Arguments(i + 1, info) : []).Concat(Initializers(called ? _code.After(i + 1) : i + 1, info)))
                    yield return value;
            }
            // new Process { StartInfo = { Arguments = value } }
            else if (_code.IsWord(i, "StartInfo") && _code.At(i + 1).Is("=") && _code.At(i + 2).Is("{"))
                foreach (var value in Initializers(i + 2, new(word, Part.Program, -1, Owner(i + 2), 0, 0)))
                    yield return value;
            else if (PartOf(i) is { } part && _code.At(i - 1).Is(".") && _code.At(i + 1) is { Kind: TokenKind.Symbol, Value: "=" or "+=" or "&=" or "??=" })
            {
                var (info, owner) = IsInfo(i - 2) ? (true, IsStatement(i + 1) ? Variable(i - 2) : -1)
                    : StartsStatement(i - 1) && blocks.TryPeek(out var block) ? block : default;
                if (info)
                    yield return new(word, part, -1, owner, i + 2, End(i + 2));
            }
        }
    }

    // The arguments of a call. The one that decides what runs is the first, and a program has its arguments behind it.
    private IEnumerable<Value> Arguments(int open, Value first)
    {
        foreach (var (start, end) in _code.Arguments(open).Where(argument => argument.Start < argument.End))
        {
            yield return first with { Start = start, End = end };
            first = first with { Part = first.Part == Part.Program ? Part.Arguments : Part.Other };
        }
    }

    // { FileName = "...", Arguments = value }, after With and with leading dots in VB.
    private IEnumerable<Value> Initializers(int index, Value info)
    {
        if (!_csharp && _code.IsWord(index, "With"))
            index++;
        if (_code.At(index).Is("{"))
            foreach (var (start, end) in _code.Arguments(index))
            {
                int name = _code.At(start).Is(".") ? start + 1 : start;
                if (PartOf(name) is { } part && _code.At(name + 1).Is("="))
                    yield return info with { Part = part, Start = name + 2, End = end };
            }
    }

    private Part? PartOf(int index) => _code.IsWord(index, "FileName") ? Part.Program : _code.IsWord(index, "Arguments") ? Part.Arguments : null;

    // The receiver of the first value with a token that counts. A ProcessStartInfo inside a value has values of its own.
    private string? First(IEnumerable<Value> values, Func<int, bool> counts)
    {
        // Index of the next token that counts or creates a ProcessStartInfo, from each token on.
        var next = new int[_code.Tokens.Count + 1];
        next[^1] = _code.Tokens.Count;
        for (int i = _code.Tokens.Count - 1; i >= 0; i--)
            next[i] = counts(i) || IsCreation(i) ? i : next[i + 1];
        return values.FirstOrDefault(value =>
        {
            int i = next[value.Start];
            while (i < value.End && IsCreation(i))
            {
                i = _code.At(i + 1).Is("(") ? _code.After(i + 1) : i + 1;
                if (!_csharp && _code.IsWord(i, "With"))
                    i++;
                i = next[_code.At(i).Is("{") ? _code.After(i) : i];
            }
            return i < value.End;
        }).Receiver;
    }

    // The tokens of a value, with the values of constants in their places.
    private IEnumerable<Token> Expand(int start, int end, int depth = 0) => Enumerable.Range(start, end - start).SelectMany(i =>
        depth < MaxDepth && _code.Tokens[i] is { Kind: TokenKind.Word, Member: false, Value: var name } && _constants.TryGetValue(name, out var value) && value.End <= i
            ? Expand(value.Start, value.End, depth + 1).Prepend(new(TokenKind.Symbol, "(")).Append(new(TokenKind.Symbol, ")")) : [_code.Tokens[i]]);

    // new ProcessStartInfo, or new(...) for a variable or property of that type.
    private bool IsCreation(int index) => _code.IsWord(index, "ProcessStartInfo") && _code.IsWord(_code.Start(index + 1), "New", "new")
        || _csharp && _code.IsWord(index, "new") && _code.At(index + 1).Is("(") && _code.At(index - 1).Is("=") && IsInfo(index - 2);

    private bool Creates(int index) => _code.IsWord(index, "New", "new")
        && (_csharp && _code.At(index + 1).Is("(") || Enumerable.Range(index + 1, 5).Any(i => _code.IsWord(i, "ProcessStartInfo") && _code.Start(i + 1) == index));

    private bool IsInfo(int index) => _code.IsWord(index, "StartInfo")
        || _code.At(index) is { Kind: TokenKind.Word, Member: false } variable && _infos.Contains(variable.Value);

    // The bracket of Process.Start.
    private bool IsStart(int open) => _code.At(open).Is("(") && _code.IsWord(open - 1, "Start") && _code.At(open - 2).Is(".") && _code.IsWord(open - 3, "Process");

    // The position of the variable that a statement gives a new ProcessStartInfo, also inside of a new process, or -1.
    private int Owner(int creation)
    {
        // new Process { StartInfo = new ProcessStartInfo() }
        bool inProcess = _code.At(creation - 1).Is("=") && _code.IsWord(_code.Start(creation - 1), "StartInfo");
        if (inProcess && _code.Enclosing(creation) is >= 0 and var open)
            creation = _code.Start(_code.IsWord(open - 1, "With") ? open - 1 : open);
        int sign = creation - 1, start = _code.Start(sign), target = _code.IsWord(start - 1, "As") ? start - 2 : sign - 1;
        return (_code.At(sign).Is("=") || _code.IsWord(sign, "As")) && IsStatement(sign) && (inProcess || IsInfo(target)) ? Variable(target) : -1;
    }

    // The position of the variable at this place, or of the one in front of .StartInfo, or -1.
    private int Variable(int index)
    {
        if (_code.IsWord(index, "StartInfo"))
            index -= 2;
        return Name(index) is null ? -1 : index;
    }

    private string? Name(int index) => _code.At(index) is { Kind: TokenKind.Word, Member: false } word
        && !Vocabulary.Known.Contains(word.Value, csharp: true) ? word.Value : null;

    // The variable that receives the value behind a sign, or null for a property or an entry. In the braces of C#, a property has no dot.
    private string? Target(int sign) => _code.IsWord(_code.Start(sign) - 1, "As") ? Name(_code.Start(sign) - 2)
        : _csharp && _code.At(sign - 2) is { Kind: TokenKind.Symbol, Value: "{" or "," } && _code.At(End(sign + 1, inList: true)) is { Kind: TokenKind.Symbol, Value: "}" or "," }
        ? null : Name(sign - 1);

    // Dim path = "...", Dim path As String = "..." or string path = "...".
    private bool IsDeclaration(int sign) => !_csharp ? _code.IsWord(_code.Start(sign) - 1, "As", "Dim", "Static", "Const", "Using")
        : _code.At(sign - 2) is { Kind: TokenKind.Word } type ? !Vocabulary.NoTypes.Contains(type.Value, csharp: true)
        : _code.At(sign - 2) is { Kind: TokenKind.Symbol, Value: "]" or ">" or "?" };

    // In VB a comparison has the same sign as an assignment, but its left side does not start the statement.
    private bool Assigns(int sign) => _code.At(sign).Is("=") ? _csharp || IsStatement(sign)
        : _code.At(sign) is { Kind: TokenKind.Symbol, Value: "+=" or "&=" or "??=" };

    private bool IsStatement(int sign)
    {
        int start = _code.Start(sign);
        return IsDeclaration(sign) || StartsStatement(_code.At(start - 1).Is(".") ? start - 1 : start);
    }

    private bool StartsStatement(int index) => _code.At(index - 1) is { Kind: TokenKind.None } or { Kind: TokenKind.Symbol, Value: "\n" or ":" or ";" or "{" or "}" }
        || _code.IsWord(index - 1, "Then", "Else");

    // The end of a statement, or of one value in a list.
    private int End(int index, bool inList = false)
    {
        while (index < _code.Tokens.Count && !_code.At(index).IsClose && !_code.At(index).Is(";") && !(inList && _code.At(index).Is(","))
            && !(!_csharp && _code.At(index) is { Kind: TokenKind.Symbol, Value: "\n" or ":" }))
            index = _code.At(index).IsOpen ? _code.After(index) : index + 1;
        return index;
    }
}
