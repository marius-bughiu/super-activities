using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Finds credentials that a workflow holds as plain text. It follows String variables through
// the assignments of one workflow. Invoked workflows and code are out of reach.
internal sealed class CredentialText
{
    private const string Secure = "System.Security.SecureString";
    // These copy a SecureString to plain text in unmanaged memory and return a pointer to it.
    private static readonly string[] Marshaling =
    [
        "SecureStringToBSTR", "SecureStringToGlobalAllocUnicode", "SecureStringToGlobalAllocAnsi",
        "SecureStringToCoTaskMemUnicode", "SecureStringToCoTaskMemAnsi",
    ];
    private readonly WorkflowScan _scan;
    private readonly SecretScanner _names;
    private readonly HashSet<string> _plain;
    private HashSet<string>? _pointers;

    internal CredentialText(WorkflowScan scan, SecretScanner names)
    {
        (_scan, _names) = (scan, names);
        _plain = new(scan.CSharp ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        // A String with a credential name, and one that receives an output with such a name.
        foreach (var (variable, _) in scan.Variables)
            if (IsText(variable.Type) && names.IsCredentialName(variable.DisplayName))
                _plain.Add(variable.DisplayName);
        foreach (var activity in scan.Activities)
            foreach (var member in WorkflowScan.Members(activity))
                if (member.Model is IArgumentModel { Direction: ArgumentDirection.Out or ArgumentDirection.InOut } output && IsText(output.Type)
                    && names.IsCredentialName(member.Name) && scan.Read(activity, output).Variable is { } name)
                    _plain.Add(name);
        // Each new name leads to the assignments that read it, so a long chain of copies is followed once.
        var pending = new Queue<string>(_plain);
        var readers = new Dictionary<string, List<(string Name, Expression Value, int Index)>>(_plain.Comparer);
        foreach (var (name, value) in scan.Values)
            if (!IsText(value.TypeOf(name)) || _plain.Contains(name))
                continue;
            else if (Find(value) is not null)
                Add(name);
            else
                foreach (int index in Enumerable.Range(0, value.Tokens.Count).Where(index => IsPlainName(value, index)))
                {
                    if (!readers.TryGetValue(value.Tokens[index].Value, out var places))
                        readers[value.Tokens[index].Value] = places = [];
                    places.Add((name, value, index));
                }
        while (pending.TryDequeue(out string? source))
            foreach (var (name, value, index) in readers.GetValueOrDefault(source) ?? [])
                if (!_plain.Contains(name) && !OnlyChecks(value, index, index + 1))
                    Add(name);

        void Add(string name)
        {
            if (_plain.Add(name))
                pending.Enqueue(name);
        }
    }

    // Describes the first plain-text credential that the expression reveals, or null.
    internal string? Find(Expression value)
    {
        for (int i = 0; i < value.Tokens.Count; i++)
        {
            var token = value.Tokens[i];
            if (IsPlainName(value, i) && _plain.Contains(token.Value) && !OnlyChecks(value, i, i + 1))
                return token.Value;
            if (token.IsOpen && value.At(i + 1) is { Kind: TokenKind.Text } key && value.At(i + 2).IsClose
                && _names.IsCredentialName(key.Value) && IsLookup(value, i - 1) && !OnlyChecks(value, value.Start(i + 3), i + 3))
                // The argument of a function can be the credential itself. A digit is rare in a name.
                return Source(value, i - 1) + (key.Value.Any(char.IsDigit) ? "(...)" : $"(\"{key.Value}\")");
        }
        return Conversions(value).Any(range => !OnlyChecks(value, range.Start.Value, range.End.Value)) ? "a converted SecureString" : null;
    }

    // Two scopes can use one name for a String and a SecureString.
    private static bool IsPlainName(Expression value, int index) => value.IsReference(index) && value.TypeOf(value.Tokens[index].Value) != Secure;

    // Config("ApiToken"), row.Item("Password") and dt.Rows(0)("Password") read a credential from a
    // dictionary or a row. Any other method may only ask about the name.
    private static bool IsLookup(Expression value, int last) => value.At(last).IsClose
        || (value.At(last).Member ? value.IsWord(last, "Item", "Field", "SpecificContent") : value.IsReference(last));

    // Name of what the lookup reads, without any arguments.
    private static string Source(Expression value, int last)
    {
        string arguments = "";
        if (value.At(last).IsClose)
            (last, arguments) = (value.Open(last) - 1, "(...)");
        string name = value.At(last) is { Kind: TokenKind.Word } word ? word.Value : "";
        return (value.At(last).Member && value.At(last - 2) is { Kind: TokenKind.Word } owner ? owner.Value + "." : "") + name + arguments;
    }

    // Tokens that turn a protected credential into text. ST-SEC-009 covers SecureString variables
    // and arguments, so skipDeclared leaves them out. A String was never protected.
    internal IEnumerable<Range> Conversions(Expression value, bool skipDeclared = false)
    {
        bool? marshals = null;
        for (int i = 0; i < value.Tokens.Count; i++)
        {
            var token = value.Tokens[i];
            if (token.Kind != TokenKind.Word)
                continue;
            bool pointer = value.IsWord(i, "PtrToStringUni", "PtrToStringBSTR", "PtrToStringAnsi", "PtrToStringAuto", "PtrToStringUTF8"), constructor = value.IsWord(i, "NetworkCredential");
            // The output of Get Username/Password, or a .NET credential.
            bool variable = !token.Member && value.TypeOf(token.Value) is "UiPath.Core.Activities.PasswordCredentials" or "System.Net.NetworkCredential";
            if (!pointer && !constructor && !variable)
                continue;
            int close = value.At(i + 1).Is("(") ? value.After(i + 1) : i + 1;
            var (start, end) = (value.Start(close), close);
            // The constructor often stands in brackets of its own.
            while (value.At(end).Is(")") && value.At(start - 1).Is("(") && (value.IsGroup(start - 1) || value.IsWord(start - 2, "If")))
                (start, end) = (start - 1, end + 1);
            if (!pointer)
            {
                if (!value.At(end).Is(".") || !value.IsWord(end + 1, "Password"))
                    continue;
                end += 2;
            }
            // The user name says nothing about the password, and an empty password protects nothing.
            var (from, to) = constructor ? PasswordArgument(value, i + 1) : (i + 1, close);
            var sources = Enumerable.Range(from, to - from).Where(value.IsReference).Select(index => value.Tokens[index].Value).ToArray();
            // A pointer can lead to any text. This code or an assignment must have made it from a SecureString.
            if (pointer && !(marshals ??= Marshals(value)) && !sources.Any(Pointers().Contains))
                continue;
            if (variable || sources.Length > 0 && !(skipDeclared && sources.Any(source => value.TypeOf(source) == Secure))
                && !(constructor && (sources.All(source => value.TypeOf(source) == "System.String") || IsPlainText(value, from, to))))
                yield return start..end;
        }
    }

    // The value is joined from parts, or it passes through ToString, Trim or CStr. None of this reads a SecureString.
    private static bool IsPlainText(Expression value, int start, int end)
    {
        int last = value.At(end - 1).Is(")") ? value.Open(end - 1) - 1 : end - 1;
        return value.IsWord(last, SameText) && !value.IsWord(last, "CObj")
            || Enumerable.Range(start, end - start).Any(i => (value.At(i).Is("+") || value.At(i).Is("&")) && value.Enclosing(i) == value.Enclosing(start));
    }

    private static bool Marshals(Expression value) => Enumerable.Range(0, value.Tokens.Count).Any(index => value.IsWord(index, Marshaling));

    // Variables that receive such a pointer.
    private HashSet<string> Pointers() => _pointers ??= _scan.Values.Where(entry => Marshals(entry.Value))
        .Select(entry => entry.Name).ToHashSet(_plain.Comparer);

    // New NetworkCredential(userName, password), in any order with names.
    private static (int Start, int End) PasswordArgument(Expression value, int open)
    {
        if (!value.At(open).Is("("))
            return (open, open);
        var arguments = value.Arguments(open).Take(3).ToArray(); // The third one is the domain.
        int named = Array.FindIndex(arguments, argument => value.IsWord(argument.Start, "password") && (value.At(argument.Start + 1).Is(":=") || value.At(argument.Start + 1).Is(":")));
        return named >= 0 ? arguments[named] : arguments.Length > 1 ? arguments[1] : (open, open);
    }

    private static bool IsText(string? type) => WorkflowScan.TypeName(type) is "System.String" or "System.Object";

    // A length, a null check or a comparison reveals nothing worth reporting. In the statements of VB code, assigns tells
    // which "=" stores a value.
    internal static bool OnlyChecks(Expression value, int start, int end, Func<int, bool>? assigns = null)
    {
        (start, end) = Unwrap(value, start, end);
        return IsMeasured(value, end) || Compares(end) || Compares(start - 1)
            || value.Enclosing(start) is >= 0 and var open
                && (value.IsWord(open - 1, Checks) || IsMeasured(value, value.After(open)) || IsSearched(value, open, start));

        bool Compares(int index) => IsComparison(value, index) && assigns?.Invoke(index) != true;
    }

    // Only a number or a Boolean remains of the value that ends before end.
    private static bool IsMeasured(Expression value, int end) =>
        value.At(end).Is(".") && (value.IsWord(end + 1, "Length", "Count", "Success") || value.IsWord(end + 1, Checks));

    // The text that Replace looks for never reaches the result, so text.Replace(password, "***") masks
    // it. Regex.Replace and the function of VB take it as the second argument. A Regex object takes none.
    private static bool IsSearched(Expression value, int open, int start)
    {
        if (!value.IsWord(open - 1, "Replace") || value.At(start - 1).Is(":=") || value.At(start - 1).Is(":") || IsRegex(value, open - 3))
            return false;
        bool function = !value.At(open - 1).Member || value.IsWord(open - 3, "Regex", "Strings", "VisualBasic");
        return value.Argument(start) == (function ? 1 : 0);
    }

    // The receiver that ends at last is a variable of that type, or New Regex("...").
    private static bool IsRegex(Expression value, int last)
    {
        if (value.At(last) is { Kind: TokenKind.Word, Member: false } variable)
            return value.TypeOf(variable.Value) == "System.Text.RegularExpressions.Regex";
        if (value.At(last).Is(")") && value.IsGroup(value.Open(last)))
            last--;
        return value.At(last).Is(")") && value.IsWord(value.Open(last) - 1, "Regex");
    }

    // Functions that only return a number, a Boolean or a name, whichever argument is the credential.
    private static readonly string[] Checks =
    [
        "Equals", "ReferenceEquals", "Contains", "StartsWith", "EndsWith", "IsMatch", "Compare", "CompareOrdinal", "CompareTo", "StrComp",
        "IsNullOrEmpty", "IsNullOrWhiteSpace", "IsNothing", "IsDBNull", "Len", "NameOf", "nameof",
        "IndexOf", "IndexOfAny", "LastIndexOf", "LastIndexOfAny", "InStr", "InStrRev", "Any", "All",
    ];

    private static readonly string[] SameText =
    [
        "ToString", "Trim", "TrimStart", "TrimEnd", "ToLower", "ToUpper", "ToLowerInvariant", "ToUpperInvariant",
        "CStr", "CObj", "LTrim", "RTrim", "LCase", "UCase",
    ];

    // Includes brackets, casts, functions and members that pass the same text on, as in CStr(x).Trim.
    internal static (int Start, int End) Unwrap(Expression value, int start, int end)
    {
        while (true)
            if (value.At(end).Is(".") && value.IsWord(end + 1, SameText))
                end = value.At(end + 2).Is("(") ? value.After(end + 2) : end + 2;
            else if (value.IsCast(start - 1))
                start -= 3;
            else if (value.At(end).Is(")") && value.At(start - 1).Is("(") && (value.IsGroup(start - 1) || value.IsWord(start - 2, SameText)))
                (start, end) = (value.IsGroup(start - 1) ? start - 1 : value.Start(start - 1), end + 1);
            else
                return (start, end);
    }

    // VB also orders text with the signs that C# only accepts between numbers.
    internal static bool IsComparison(Expression value, int index) => value.At(index).Kind == TokenKind.Symbol
        ? value.At(index).Value is "==" or "!=" or "<>" || !value.CSharp
            && (value.At(index).Value is "<" or ">" or "<=" or ">=" || value.At(index).Is("=") && !IsInitializer(value, index))
        : value.CSharp ? value.IsWord(index, "is") : value.IsWord(index, "Is", "IsNot", "Like");

    // New With {.pass = password} stores the value, like every "=" in C#.
    private static bool IsInitializer(Expression value, int index) => value.At(value.Enclosing(index)).Is("{") && value.At(index - 2).Is(".")
        && (value.At(index - 3).Is("{") || value.At(index - 3).Is(",") || value.IsWord(index - 3, "Key"));
}
