using System.Globalization;
using System.Text.RegularExpressions;
using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>
/// The credentials that the users of a value name. A property such as Password can take its value from a variable, an argument or a
/// shared object in another place of the file, and nothing there says what the value is. Code can also name it, as in
/// "Password=" &amp; code.
/// </summary>
internal sealed partial class CredentialFlow
{
    /// <summary>A part of a file whose values belong to the same credentials.</summary>
    private sealed class Part
    {
        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        /// <summary>The parts with the same credentials: the ones inside, and the ones that this part takes its values from.</summary>
        internal HashSet<Part> Others { get; } = [];
        /// <summary>The references, expressions and names of arguments in this part.</summary>
        internal List<XamlValue> Uses { get; } = [];
        /// <summary>A text has no entries. What code finds in it by a key, as in code["Password=".Length..], is a part of the same text.</summary>
        internal bool IsText { get; set; }
    }

    // No useful target of an assignment names as many variables. Many assignments can share a target.
    private const int MaxVariables = 100;
    // No secret alone, but one behind the name of a password or a key, and behind Basic and Bearer.
    internal const string Sample = "bWU6VHVsaXAtNDgyMS1yYWlu";
    // One text can join many variables. Above this number they are not told apart.
    private const int MaxSamples = 20;
    // Between the settings of a connection string, the parameters of an address and the properties in JSON.
    private static readonly char[] Separators = [';', '&', '?', ','];
    private readonly List<Part> _parts = [];
    // Stands for every variable and argument, because an expression has too many parts to read all of them. Rather hide too much then.
    private readonly Part _any;
    private readonly Dictionary<XamlObject, Part> _objects = [];
    // Visual Basic ignores the case, C# needs the exact name. Variables with the same name in several activities count as one.
    private readonly Dictionary<string, Part> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _credentials = new(StringComparer.Ordinal);
    private readonly List<(string Argument, Part Value)> _defaults = [];
    private readonly List<(Part Part, XamlText[] Target)> _assignments = [];
    private readonly AssignmentTarget _target = new();
    private readonly List<XamlText> _texts = [];

    // versions: What is compared, so the credentials of both versions count.
    // isNode: Whether an object is an activity or a step. Its key, such as the value of a case, says nothing about what it does.
    internal CredentialFlow(IEnumerable<IReadOnlyList<XamlMember>> versions, Func<XamlObject, bool> isNode)
    {
        _any = New();
        foreach (var members in versions) Read(members, isNode);
        _any.Others.UnionWith(_variables.Values);
        foreach (var (argument, value) in _defaults)
            if (_variables.TryGetValue(argument, out var part)) part.Others.Add(value);
        var known = new Dictionary<XamlText, Part[]>();
        foreach (var (part, target) in _assignments)
        {
            int count = 0;
            foreach (var text in target)
            {
                if (!known.TryGetValue(text, out var variables)) known[text] = variables = [.. Variables(text, entries: true)];
                // Rather hide too much then.
                if ((count += variables.Length) > MaxVariables) part.Names.Add("password");
                else foreach (var variable in variables) variable.Others.Add(part);
            }
        }
        var read = new HashSet<(TextKind, string)>();
        foreach (var use in _parts.SelectMany(part => part.Uses).OfType<XamlText>())
            if (use.IsExpression && read.Add((use.Kind, use.Text))) Samples(use);
        // One value can lead to the next one, also in a circle. There are only a few credentials, so this ends soon.
        var open = new Stack<Part>(_parts.Where(part => part.Names.Count > 0));
        while (open.TryPop(out var part))
        {
            foreach (var use in part.Uses)
                if (use is XamlText text) part.Others.UnionWith(Variables(text, entries: false));
                // A reference to a step is only a connection.
                else if (use is XamlReference { Target: { } target } && !WorkflowTree.IsStep(target) && _objects.TryGetValue(target, out var source)) part.Others.Add(source);
            part.Uses.Clear();
            foreach (var other in part.Others)
            {
                int count = other.Names.Count;
                other.Names.UnionWith(part.Names);
                if (other.Names.Count > count) open.Push(other);
            }
        }
    }

    internal static CredentialFlow Of(params WorkflowTree[] versions) =>
        new(versions.Select(tree => tree.Source.Members), value => Array.Exists(versions, tree => tree.Find(value) != null));

    /// <summary>The credentials that the values in an object belong to, with the ones of everything around it.</summary>
    internal IReadOnlyCollection<string> Names(XamlObject? value) => value != null && _objects.TryGetValue(value.Original, out var part) ? part.Names : [];

    private void Read(IReadOnlyList<XamlMember> root, Func<XamlObject, bool> isNode)
    {
        var open = new Stack<(IReadOnlyList<XamlMember> Members, Part Part, string Path)>([(root, New(), "")]);
        while (open.TryPop(out var next))
            foreach (var member in next.Members)
            {
                string place = SafeText.End(ValueDiff.Join(next.Path, member.Name));
                var part = Inside(next.Part, place);
                // The file has the default value of an argument at its first element, such as Main.in_Name.
                if (next.Members == root && member.Key.StartsWith('{'))
                {
                    var value = New();
                    part.Others.Add(value);
                    _defaults.Add((Plain(member.Name[(member.Name.LastIndexOf('.') + 1)..]), value));
                    part = value;
                }
                foreach (var item in member.Items)
                {
                    bool node = item is XamlObject activity && isNode(activity), keyed = item.Key != null && !node;
                    string path = keyed ? SafeText.End(ValueDiff.Named(place, item.Key!.Index)) : place;
                    var around = keyed ? Inside(part, path) : part;
                    if (item is XamlObject inner)
                    {
                        _objects[inner] = around = Own(inner, around);
                        open.Push((inner.Members, around, node ? "" : path));
                    }
                    // An ArgumentValue has the name of its argument as a text.
                    else if (item is XamlReference or XamlText { IsExpression: true } || member.Name == "ArgumentName") around.Uses.Add(item);
                }
            }
    }

    // An argument, a variable, an assignment and an object that another place can use belong to more than the part around them.
    private Part Own(XamlObject value, Part around)
    {
        Part part;
        if (value.Type is { IsXaml: true, Text: "Property" } or { IsActivityType: true, Text: "Variable" } && value.Text("Name")?.Verbatim is { } verbatim)
        {
            string name = Plain(verbatim);
            _names.Add(name);
            if (!_variables.TryGetValue(name, out part!)) _variables[name] = part = New(Credential(name));
            string? type = (value.Text("Type") ?? value.Text(XamlObject.TypeArguments))?.Canonical;
            part.IsText |= type != null && (type == XamlTypeName.String || type.EndsWith("(" + XamlTypeName.String + ")", StringComparison.Ordinal));
        }
        else
        {
            _texts.Clear();
            string[] credentials = _target.Credentials(value, _texts);
            if (credentials.Length == 0 && _texts.Count == 0 && (value.Name == null || WorkflowTree.IsStep(value))) return around;
            part = New(credentials);
            if (_texts.Count > 0) _assignments.Add((part, [.. _texts]));
        }
        around.Others.Add(part);
        return part;
    }

    private Part Inside(Part part, string path)
    {
        if (Credential(path) is not { } name || part.Names.Contains(name)) return part;
        var inner = New(name);
        part.Others.Add(inner);
        return inner;
    }

    private Part New(params ReadOnlySpan<string?> names)
    {
        var part = new Part();
        foreach (string? name in names)
            if (name != null) part.Names.Add(name);
        _parts.Add(part);
        return part;
    }

    // The same few paths stand in most activities.
    private string? Credential(string path)
    {
        if (!_credentials.TryGetValue(path, out string? name)) _credentials[path] = name = SafeText.Credential(path);
        return name;
    }

    // The variables and arguments that an expression reads or writes, or the one with this name.
    // entries: Whether an entry counts for the whole variable. Config("DbPassword") says nothing about the other values of Config, but
    // a value for any entry counts if the whole variable is a credential.
    private HashSet<Part> Variables(XamlText text, bool entries)
    {
        if (text.IsExpression)
        {
            var code = Code(text);
            return code.IsComplete ? [.. References(code, entries).Select(reference => reference.Variable)] : [_any];
        }
        // Such as the ArgumentName of an ArgumentReference or the Name of a Variable.
        return _variables.TryGetValue(Plain(text.Text), out var named) ? [named] : [];
    }

    private static Expression Code(XamlText text) => Expression.Whole(text.Text, text.Kind == TextKind.CSharp);

    // C# ignores invisible signs in a name. In Visual Basic two names that look the same count as one.
    private static string Plain(string name) => name.Any(TokenReader.IsFormatting) ? string.Concat(name.Where(c => !TokenReader.IsFormatting(c))) : name;

    // A variable can have the name of a function, a type or a parameter in the code, such as Text or Path.
    private IEnumerable<(int Index, Part Variable)> References(Expression code, bool entries)
    {
        for (int i = 0; i < code.Tokens.Count; i++)
            if (code.IsRead(i) && _variables.TryGetValue(code.At(i).Value, out var part) && (!code.CSharp || _names.Contains(code.At(i).Value)) && (entries || part.IsText || !IsEntry(code, i + 1)))
                yield return (i, part);
    }

    // A variable is a credential where a text would be one, as in "Password=" & code or Connect(password:=code). So the check for texts
    // decides, with a sample in the place of the variable.
    private void Samples(XamlText text)
    {
        const char mark = '\u0001';
        var code = Code(text);
        if (!code.IsComplete) _any.Names.Add("password");
        // Nothing around the variable says what it is.
        if (code.Tokens.Count == 1 || References(code, entries: false).ToArray() is not { Length: > 0 } references) return;
        var texts = new Dictionary<int, string>();
        // A text can have the same sign as an escape sequence. No other mark may stay.
        for (int i = 0; i < code.Tokens.Count; i++)
            if (code.At(i) is { Kind: TokenKind.Text } token && token.Value.Contains(mark)) texts[i] = token.Value.Replace(mark, ' ');
        var marked = new List<Part[]>();
        foreach (var (index, variable) in references) texts[index] = Mark([variable]);
        // A call such as String.Format("Password={0}", code) puts the variables into its text.
        foreach (var call in references.GroupBy(reference => code.Enclosing(reference.Index)))
            if (code.At(call.Key + 1) is { Kind: TokenKind.Text } format && code.At(call.Key + 2).Is(","))
            {
                var values = call.GroupBy(reference => code.Argument(reference.Index) - 1)
                    .ToDictionary(argument => argument.Key.ToString(CultureInfo.InvariantCulture), argument => Mark([.. argument.Select(reference => reference.Variable)]));
                texts[call.Key + 1] = Placeholder().Replace(texts.GetValueOrDefault(call.Key + 1, format.Value), match => values.GetValueOrDefault(match.Groups[1].Value, ""));
            }
        foreach (var literal in code.With(texts).Literals)
            foreach (string value in literal.Text.Split(SecretScanner.Hole))
            {
                // Every second part is the number of a variable.
                string[] parts = value.Split(mark);
                if (parts.Length < 3 || Secret(Join(0, parts.Length, Sample)) is not { } all) continue;
                bool known = Secret(Join(0, parts.Length, "")) != null;
                for (int i = 1; i < parts.Length; i += 2)
                    if ((parts.Length > 2 * MaxSamples ? all : Secret(Around(i, known))) is { } secret)
                        foreach (var variable in marked[int.Parse(parts[i], CultureInfo.InvariantCulture)]) variable.Names.Add(Credential(secret) ?? "password");

                string Join(int start, int end, string sample) => string.Concat(parts[start..end].Select((part, i) => (start + i) % 2 == 0 ? part : sample));
                string? Secret(string joined) => SafeText.Secret(joined, names: literal.Name);

                // known: The text has a secret of its own, as in "Server=" & host & ";Password=...". Then only the setting with this variable counts.
                string Around(int index, bool known)
                {
                    string before = Join(0, index, ""), after = Join(index + 1, parts.Length, "");
                    if (known) (before, after) = (before[(before.LastIndexOfAny(Separators) + 1)..], after.IndexOfAny(Separators) is >= 0 and var end ? after[..end] : after);
                    return before + Sample + after;
                }
            }

        string Mark(Part[] variables)
        {
            marked.Add(variables);
            return $"{mark}{marked.Count - 1}{mark}";
        }
    }

    // {0} or {1,10:N2} in a format.
    [GeneratedRegex(@"\{([0-9]+)[^{}]*\}")]
    private static partial Regex Placeholder();

    // Only an index has a key, as in Config("Login"), rows(0)("Password") or row.Item("Id"). A call has arguments, as in code.Replace("Password", "").
    private static bool IsEntry(Expression code, int next)
    {
        for (bool index = true; ; index = true)
        {
            for (; code.At(next).Is("."); next += 2) index = code.IsWord(next + 1, "Item");
            if (!code.At(next).IsOpen) return false;
            if (index && code.At(next + 1) is { Kind: TokenKind.Text, IsNumber: false }) return true;
            next = code.After(next);
        }
    }
}
