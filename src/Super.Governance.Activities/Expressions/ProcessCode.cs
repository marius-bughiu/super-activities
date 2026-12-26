using System.Text;
using Super.Shared;

namespace Super.Governance.Activities;

// Finds the program starts and PowerShell scripts that the code of Invoke Code builds from values.
// It follows ProcessStartInfo through constructors, initializers and assignments. Of its members
// only FileName and Arguments decide what runs.
internal sealed class ProcessCode
{
    // Variables that hold each other's text must not keep Studio busy.
    private const int MaxDepth = 5, MaxReads = 1000;
    private readonly Expression _code;
    private readonly bool _csharp;
    // Variables that only ever hold a ProcessStartInfo which this code creates.
    private readonly HashSet<string> _infos;
    // Index of the next variable, outside text or creation of a ProcessStartInfo, from each token on.
    private readonly int[] _next;
    // Whether each token reads text of the argument, or null if every variable counts.
    private readonly bool[]? _carries;

    // A value that a variable receives. Block is the bracket or keyword that opens the block around the statement, or -1.
    private readonly record struct Store(string Name, int Start, int End, int Block, bool Replaces);
    private readonly List<Store> _stores = [];

    // With an argument, only its text counts as a value, and only where it can reach the call.
    private ProcessCode(Expression code, string? argument = null)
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
        var blocks = ReadBlocks();
        for (int i = 1; i < code.Tokens.Count; i++)
            if (code.At(i) is { Kind: TokenKind.Symbol, Value: "=" or "+=" or "&=" or "??=" } sign && Target(i) is { } target)
            {
                // The only statement behind a condition does not always run.
                int start = IsDeclared(i) ? -1 : code.Start(i);
                bool always = start < 0 || !code.IsWord(start - 1, "Then", "Else", "else") && !code.At(start - 1).Is(")");
                _stores.Add(new(target, i + 1, ValueEnd(i + 1), blocks[i], sign.Value == "=" && always));
            }
        _carries = argument is null ? null : ReadCarriers(argument, blocks);
        _next = new int[code.Tokens.Count + 1];
        _next[^1] = code.Tokens.Count;
        for (int i = code.Tokens.Count - 1; i >= 0; i--)
            _next[i] = (_carries is null ? code.IsReference(i) && !_infos.Contains(code.Tokens[i].Value) || code.IsExternal(i) : _carries[i] && ValueFlow.Carries(code, i, Assigns))
                || IsCreation(i) ? i : _next[i + 1];
    }

    // The places that read the argument or a variable with its text. The last value that is always stored before the place decides.
    private bool[] ReadCarriers(string argument, int[] blocks)
    {
        var comparer = _csharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var stores = _stores.ToLookup(store => store.Name, comparer);
        var brings = new Dictionary<int, bool>();
        var carries = new bool[_code.Tokens.Count];
        for (int i = 0; i < carries.Length; i++)
            carries[i] = _code.IsReference(i) && Holds(i);
        return carries;

        bool Holds(int index)
        {
            string name = _code.Tokens[index].Value;
            foreach (var store in stores[name].Where(store => store.End <= index).Reverse())
                if (Brings(store))
                    return true;
                else if (store.Replaces && IsInside(index, store.Block))
                    return false;
            return comparer.Equals(name, argument);
        }

        // The places in the value are all in front of the one that is read now.
        bool Brings(Store store) => brings.TryGetValue(store.Start, out bool known) ? known : brings[store.Start] =
            !Creates(store.Start) && Enumerable.Range(store.Start, store.End - store.Start).Any(i => carries[i] && ValueFlow.Carries(_code, i, Assigns));

        bool IsInside(int index, int block)
        {
            int current = blocks[index];
            while (current != block && current >= 0)
                current = blocks[current];
            return current == block;
        }
    }

    // The block around each token. A block of VB opens and closes with keywords, and each branch is one of its own.
    private int[] ReadBlocks()
    {
        var blocks = new int[_code.Tokens.Count];
        var open = new Stack<int>();
        for (int i = 0; i < blocks.Length; i++)
        {
            if (_csharp)
            {
                int around = _code.Enclosing(i);
                blocks[i] = around < 0 || _code.At(around).Is("{") ? around : blocks[around];
                continue;
            }
            bool start = StartsStatement(i), branch = start && _code.IsWord(i, "Else", "ElseIf", "Case", "Catch", "Finally");
            if (branch || start && _code.IsWord(i, "End", "Next", "Loop") && !(_code.IsWord(i, "End") && _code.At(i + 1).Kind != TokenKind.Word))
                open.TryPop(out _);
            blocks[i] = open.TryPeek(out int outer) ? outer : -1;
            // If with a statement behind Then has no End If. Sub() and Function() open a block if a new line follows.
            if (branch || start && (_code.IsWord(i, "For", "While", "Do", "Select", "Try", "Using", "With", "SyncLock") || _code.IsWord(i, "If") && !HasThen(i))
                || _code.IsWord(i, "Sub", "Function") && _code.At(i + 1).Is("(") && _code.At(_code.After(i + 1)).Is("\n"))
                open.Push(i);
        }
        return blocks;

        bool HasThen(int index)
        {
            int end = StatementEnd(index);
            return Enumerable.Range(index, end - index).Any(i => _code.IsWord(i, "Then") && i + 1 < end);
        }
    }

    // The variable that receives the value behind a sign, or null for a property and for a comparison in VB.
    private string? Target(int sign) => IsDeclared(sign) ? Name(_code.Start(sign) - 2)
        : _csharp || StartsStatement(sign - 1) || _code.IsWord(sign - 2, "Dim", "Static", "Const", "Using")
            || _code.At(sign - 2).Is(",") && _code.Enclosing(sign) < 0 ? Name(sign - 1) : null;

    // Dim path As String = "..."
    private bool IsDeclared(int sign) => !_csharp && _code.IsWord(_code.Start(sign) - 1, "As");

    // In VB an assignment looks like a comparison. This also finds the one to a property or an entry.
    private bool Assigns(int sign) => !_csharp && _code.At(sign).Is("=") && (Target(sign) is not null
        || StartsStatement(_code.Start(sign)) || _code.At(_code.Start(sign) - 1).Is(".") && StartsStatement(_code.Start(sign) - 1));

    // A value ends with its statement or in front of the next one of the list.
    private int ValueEnd(int index)
    {
        int end = StatementEnd(index);
        while (index < end && !_code.At(index).Is(","))
            index = _code.At(index).IsOpen ? _code.After(index) : index + 1;
        return Math.Min(index, end);
    }

    // The call or property that receives a value which is not a literal, or null.
    internal static string? Find(Expression code) => new ProcessCode(code).Find();

    // The call that receives an argument of the code, also through its variables, or null if there is none or the code checks the value.
    internal static string? Find(Expression code, string argument)
    {
        var reader = new ProcessCode(code, argument);
        return Enumerable.Range(0, code.Tokens.Count).Any(i => reader._carries![i] && ValueFlow.Asks(code, i, reader.Assigns) && ValueFlow.IsQuestion(code, i))
            ? null : reader.Find();
    }

    // The text of each program start: the program first and then its arguments. It includes the text of variables in the code.
    internal static IEnumerable<string> CommandLines(Expression code) => new ProcessCode(code).CommandLines();

    // Owner is the variable that holds the ProcessStartInfo or the process, and Initializer the bracket behind the creation.
    // Created is the text that the constructor receives.
    private sealed record Launch(string? Owner, int Initializer, string Created = "")
    {
        internal string Program = "", Arguments = "";
    }

    private IEnumerable<string> CommandLines()
    {
        var texts = _code.Literals.ToLookup(literal => literal.Position, literal => literal.Text);
        var launches = new List<Launch>();
        // Subjects of the With blocks around the current statement.
        var subjects = new Stack<string>();
        int left = MaxReads;
        for (int i = 0; i < _code.Tokens.Count; i++)
            if (_code.Tokens[i].Kind != TokenKind.Word)
                continue;
            else if (!_csharp && _code.IsWord(i, "With") && StartsStatement(i))
            {
                subjects.Push(Creates(i + 1) ? With(i) : _code.At(i + 1).Value);
                Of(subjects.Peek(), create: _code.IsWord(StatementEnd(i + 1) - 1, "StartInfo"));
            }
            else if (!_csharp && _code.IsWord(i, "With") && _code.IsWord(i - 1, "End"))
                subjects.TryPop(out _);
            else if (StartsProgram(i))
                launches.Add(new(null, -1, Read(i + 2, _code.After(i + 1))));
            else if (IsCreation(i))
            {
                bool called = _code.At(i + 1).Is("(");
                int start = _code.IsWord(i, "new") ? i : _code.Start(i + 1), end = called ? _code.After(i + 1) : i + 1;
                string? owner = !_csharp && _code.IsWord(start - 1, "With") ? With(start - 1) : _code.IsWord(start - 1, "As") ? Name(start - 2)
                    : _code.At(start - 1).Is("=") ? IsDeclared(start - 1) ? Name(_code.Start(start - 1) - 2) : Root(start - 2) : null;
                launches.Add(new(owner, !_csharp && _code.IsWord(end, "With") ? end + 1 : end, called ? Read(i + 2, end) : ""));
            }
            else if (_code.IsWord(i, "StartInfo") && _code.At(i + 1).Is("=") && _code.At(i + 2).Is("{"))
                launches.Add(new(null, i + 2));
            else if (_code.IsWord(i, "ArgumentList") && Find(i) is { } list)
                list.Arguments += _code.IsWord(i + 2, "Add") && _code.At(i + 3).Is("(") ? Read(i + 4, _code.After(i + 3))
                    : _code.At(i + 1).Is("=") && _code.At(i + 2).Is("{") ? Read(i + 3, _code.After(i + 2)) : "";
            else if (IsCommandText(i) && _code.At(i + 1) is { Kind: TokenKind.Symbol, Value: "=" or "+=" or "&=" or "??=" } && Find(i) is { } launch)
            {
                string text = Read(i + 2, ValueEnd(i + 2));
                if (!_code.IsWord(i, "FileName"))
                    launch.Arguments = _code.At(i + 1).Is("=") ? text : launch.Arguments + text;
                else if (launch.Program.Length == 0)
                    launch.Program = text;
                else
                    launches.Add(new(launch.Owner, -1) { Program = text });
            }
        return launches.Select(launch => launch.Program + launch.Created + launch.Arguments);

        static string With(int index) => $"With {index}";

        // The first word of info.FileName or process.StartInfo.FileName.
        string Root(int index) => _code.At(_code.Start(index + 1)).Value;

        // The start that a property belongs to. A process can have a StartInfo that the code does not create.
        Launch? Find(int property)
        {
            int before = property - (_code.At(property - 1).Is(".") ? 2 : 1);
            if (_code.At(before).Is("{") || _code.At(before).Is(","))
                return launches.FindLast(launch => launch.Initializer >= 0 && launch.Initializer == _code.Enclosing(property));
            string? owner = before == property - 1 ? null : StartsStatement(property - 1) ? subjects.TryPeek(out string? subject) ? subject : null : Root(property);
            return owner is null ? null : Of(owner, create: _code.IsWord(before, "StartInfo"));
        }

        Launch? Of(string owner, bool create)
        {
            var found = launches.FindLast(launch => string.Equals(launch.Owner, owner, _csharp ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
            if (found is null && create)
                launches.Add(found = new(owner, -1));
            return found;
        }

        string Read(int start, int end)
        {
            var text = new StringBuilder();
            Append(start, end, 0);
            return text.ToString();

            void Append(int from, int to, int depth)
            {
                for (int i = from; i < to && left > 0; i++)
                    if (_code.At(i) is { Kind: TokenKind.Text } part)
                        foreach (string literal in texts[part.Position])
                            text.Append(' ').Append(literal);
                    else if (Name(i) is { } name && !_infos.Contains(name) && depth < MaxDepth)
                    {
                        int current = i;
                        var stores = _stores.Where(store => string.Equals(store.Name, name, _csharp ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                            && store.End <= current).ToArray();
                        left--;
                        foreach (var store in stores.Skip(Math.Max(0, Array.FindLastIndex(stores, store => store.Replaces))))
                            Append(store.Start, store.End, depth + 1);
                    }
            }
        }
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
            else if (StartsProgram(i))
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

    private bool StartsProgram(int index) => _code.At(index + 1).Is("(")
        && (_code.IsWord(index, "Shell", "AddScript") || _code.IsWord(index, "Start") && _code.At(index - 1).Is(".") && _code.IsWord(index - 2, "Process"));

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
