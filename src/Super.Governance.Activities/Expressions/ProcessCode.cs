using Super.Shared;

namespace Super.Governance.Activities;

// Finds the program starts and PowerShell scripts that the code of Invoke Code builds from values.
// It follows ProcessStartInfo through constructors, initializers and assignments. Of its members
// only FileName and Arguments decide what runs.
internal sealed class ProcessCode
{
    private readonly Expression _code;
    private readonly bool _csharp;
    // Variables that only ever hold a ProcessStartInfo which this code creates.
    private readonly HashSet<string> _infos;
    // Index of the next variable, outside text or creation of a ProcessStartInfo, from each token on.
    private readonly int[] _next;

    // With names, only these variables count as a value, and only where their text can reach the call.
    private ProcessCode(Expression code, HashSet<string>? names = null)
    {
        (_code, _csharp) = (code, code.CSharp);
        var comparer = _csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _infos = new(comparer);
        var others = new HashSet<string>(comparer);
        for (int i = 0; i < code.Tokens.Count; i++)
        {
            // Dim info As ProcessStartInfo, or ProcessStartInfo info in C#.
            bool type = code.IsWord(i, "ProcessStartInfo");
            string? declared = !type ? null : _csharp ? Name(i + 1) : code.IsWord(code.Start(i + 1) - 1, "As") ? Name(code.Start(i + 1) - 2) : null;
            if (declared is not null)
                _infos.Add(declared);
            if ((code.At(i).Is("=") || code.At(i).Is("??=")) && (code.IsWord(i - 1, "ProcessStartInfo") ? Name(code.Start(i) - 2) : Name(i - 1)) is { } target)
                (Creates(i + 1) ? _infos : others).Add(target);
        }
        _infos.ExceptWith(others);
        _next = new int[code.Tokens.Count + 1];
        _next[^1] = code.Tokens.Count;
        for (int i = code.Tokens.Count - 1; i >= 0; i--)
            _next[i] = (names is null ? code.IsReference(i) && !_infos.Contains(code.Tokens[i].Value) || code.IsExternal(i)
                : names.Contains(code.Tokens[i].Value) && code.IsReference(i) && ValueFlow.Carries(code, i)) || IsCreation(i) ? i : _next[i + 1];
    }

    // The call or property that receives a value which is not a literal, or null.
    internal static string? Find(Expression code) => new ProcessCode(code).Find();

    // The call that receives an argument of the code, also through its variables, or null if there is none or the code checks the value.
    internal static string? Find(Expression code, string argument)
    {
        var names = new HashSet<string>(code.CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase) { argument };
        for (int count = 0; count < names.Count && count < 20;)
        {
            count = names.Count;
            var reader = new ProcessCode(code, names);
            for (int i = 1; i < code.Tokens.Count; i++)
                if (code.At(i).Is("=") && (code.IsWord(code.Start(i) - 1, "As") ? reader.Name(code.Start(i) - 2) : reader.Name(i - 1)) is { } target
                    && reader.HasValue(i + 1, reader.StatementEnd(i + 1)))
                    names.Add(target);
        }
        var last = new ProcessCode(code, names);
        // In VB an assignment looks like a comparison.
        return Enumerable.Range(0, code.Tokens.Count).Any(i => names.Contains(code.Tokens[i].Value) && code.IsReference(i)
            && !(code.At(i + 1).Is("=") && (last.StartsStatement(i) || code.IsWord(i - 1, "Dim", "Static")))
            && CredentialText.OnlyChecks(code, i, i + 1) && ValueFlow.IsQuestion(code, i)) ? null : last.Find();
    }

    private string? Find()
    {
        // Subjects of the With blocks around the current statement.
        var blocks = new Stack<bool>();
        for (int i = 0; i < _code.Tokens.Count; i++)
        {
            string word = _code.Tokens[i].Value;
            if (_code.Tokens[i].Kind != TokenKind.Word)
                continue;
            if (!_csharp && _code.IsWord(i, "With") && StartsStatement(i))
                blocks.Push(IsInfo(StatementEnd(i + 1) - 1) || Creates(i + 1));
            else if (!_csharp && _code.IsWord(i, "With") && _code.IsWord(i - 1, "End"))
                blocks.TryPop(out _);
            else if (_code.At(i + 1).Is("(") && (_code.IsWord(i, "Shell", "AddScript") || _code.IsWord(i, "Start") && _code.At(i - 1).Is(".") && _code.IsWord(i - 2, "Process")))
            {
                if (HasValue(i + 2, _code.After(i + 1)))
                    return word;
            }
            else if (IsCreation(i))
            {
                int end = _code.At(i + 1).Is("(") ? _code.After(i + 1) : i + 1;
                if (HasValue(i + 1, end) || InitializesWithValue(end))
                    return "ProcessStartInfo";
            }
            // new Process { StartInfo = { Arguments = value } }
            else if (_code.IsWord(i, "StartInfo") && _code.At(i + 1).Is("=") && _code.At(i + 2).Is("{") && InitializesWithValue(i + 2))
                return word;
            else if (IsCommandText(i) && _code.At(i - 1).Is(".") && _code.At(i + 1) is { Kind: TokenKind.Symbol, Value: "=" or "+=" or "&=" or "??=" }
                && (IsInfo(i - 2) || StartsStatement(i - 1) && blocks.TryPeek(out bool info) && info) && HasValue(i + 2, StatementEnd(i + 2)))
                return word;
        }
        return null;
    }

    private bool IsCommandText(int index) => _code.IsWord(index, "FileName", "Arguments");

    // new ProcessStartInfo, or new(...) for a variable or property of that type.
    private bool IsCreation(int index) =>
        _code.IsWord(index, "ProcessStartInfo") && _code.IsWord(_code.Start(index + 1), "New", "new")
        || _csharp && _code.IsWord(index, "new") && _code.At(index + 1).Is("(") && _code.At(index - 1).Is("=") && IsInfo(index - 2);

    private bool Creates(int index) => _code.IsWord(index, "New", "new")
        && (_csharp && _code.At(index + 1).Is("(") || Enumerable.Range(index + 1, 5).Any(i => _code.IsWord(i, "ProcessStartInfo") && _code.Start(i + 1) == index));

    private bool IsInfo(int index) => _code.IsWord(index, "StartInfo")
        || _code.At(index) is { Kind: TokenKind.Word, Member: false } variable && _infos.Contains(variable.Value);

    private string? Name(int index) => _code.At(index) is { Kind: TokenKind.Word, Member: false } word
        && !Vocabulary.Known.Contains(word.Value, csharp: true) ? word.Value : null;

    // { FileName = "...", Arguments = value }, after With and with leading dots in VB.
    private bool InitializesWithValue(int index)
    {
        if (!_csharp && _code.IsWord(index, "With"))
            index++;
        if (!_code.At(index).Is("{"))
            return false;
        int close = _code.After(index);
        for (int i = index + 1; i < close; i++)
        {
            int start = _code.At(i).Is(".") ? i + 1 : i, end = i;
            while (end < close - 1 && !_code.At(end).Is(","))
                end = _code.At(end).IsOpen ? _code.After(end) : end + 1;
            if (IsCommandText(start) && _code.At(start + 1).Is("=") && HasValue(start + 2, end))
                return true;
            i = end;
        }
        return false;
    }

    // A nested ProcessStartInfo is checked on its own.
    private bool HasValue(int start, int end)
    {
        int i = _next[start];
        while (i < end && IsCreation(i))
        {
            i = _code.At(i + 1).Is("(") ? _code.After(i + 1) : i + 1;
            if (!_csharp && _code.IsWord(i, "With"))
                i++;
            i = _next[_code.At(i).Is("{") ? _code.After(i) : i];
        }
        return i < end;
    }

    private bool StartsStatement(int index) => _code.At(index - 1) is { Kind: TokenKind.None } or { Kind: TokenKind.Symbol, Value: "\n" or ":" or ";" or "{" or "}" }
        || _code.IsWord(index - 1, "Then", "Else");

    private int StatementEnd(int index)
    {
        while (index < _code.Tokens.Count && !_code.At(index).IsClose && !_code.At(index).Is(";") && !(!_csharp && _code.At(index) is { Kind: TokenKind.Symbol, Value: "\n" or ":" }))
            index = _code.At(index).IsOpen ? _code.After(index) : index + 1;
        return index;
    }
}
