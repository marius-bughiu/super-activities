using Super.Cli.Xaml;
using Super.Shared;

namespace Super.Cli.Review;

/// <summary>
/// The credentials that the users of a value name. A property such as Password can take its value from a variable, an argument or a
/// shared object in another place of the file, and nothing there says what the value is.
/// </summary>
internal sealed class CredentialFlow
{
    /// <summary>A part of a file whose values belong to the same credentials.</summary>
    private sealed class Part
    {
        internal HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        /// <summary>The parts with the same credentials: the ones inside, and the ones that this part takes its values from.</summary>
        internal HashSet<Part> Others { get; } = [];
        /// <summary>The references, expressions and names of arguments in this part.</summary>
        internal List<XamlValue> Uses { get; } = [];
    }

    // No useful target of an assignment names as many variables. Many assignments can share a target.
    private const int MaxVariables = 100;
    private readonly List<Part> _parts = [];
    private readonly Dictionary<XamlObject, Part> _objects = [];
    // Visual Basic ignores the case. Variables with the same name in several activities count as one.
    private readonly Dictionary<string, Part> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _credentials = new(StringComparer.Ordinal);
    private readonly List<(string Argument, Part Value)> _defaults = [];
    private readonly List<(Part Part, XamlText[] Target)> _assignments = [];
    private readonly AssignmentTarget _target = new();
    private readonly List<XamlText> _texts = [];

    // versions: What is compared, so the credentials of both versions count.
    // isNode: Whether an object is an activity or a step. Its key, such as the value of a case, says nothing about what it does.
    internal CredentialFlow(IEnumerable<IReadOnlyList<XamlMember>> versions, Func<XamlObject, bool> isNode)
    {
        foreach (var members in versions) Read(members, isNode);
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
                    _defaults.Add((place[(place.LastIndexOf('.') + 1)..], value));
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
        if (value.Type is { IsXaml: true, Text: "Property" } or { IsActivityType: true, Text: "Variable" } && value.Text("Name")?.Verbatim is { } name)
        {
            if (!_variables.TryGetValue(name, out part!)) _variables[name] = part = New(Credential(name));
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
        var found = new HashSet<Part>();
        if (!text.IsExpression)
        {
            // Such as the ArgumentName of an ArgumentReference or the Name of a Variable.
            if (_variables.TryGetValue(text.Text, out var named)) found.Add(named);
            return found;
        }
        var code = new Expression(text.Text, text.Kind == TextKind.CSharp);
        for (int i = 0; i < code.Tokens.Count; i++)
            if (_variables.TryGetValue(code.At(i).Value, out var part) && code.IsReference(i) && (entries || !IsEntry(code, i + 1))) found.Add(part);
        return found;
    }

    // The first key can have any name, as in Config("Login"). Behind it only a credential says that the text is a key, as in
    // rows(0)("Password"). In text.Split(",")(0) it is none.
    private bool IsEntry(Expression code, int next)
    {
        for (bool first = true; ; first = false)
        {
            for (; code.At(next).Is("."); next += 2) first &= code.IsWord(next + 1, "Item");
            if (!code.At(next).IsOpen) return false;
            if (code.At(next + 1) is { Kind: TokenKind.Text, IsNumber: false } key && (first || Credential(SafeText.End(key.Value)) != null)) return true;
            next = code.After(next);
        }
    }
}
