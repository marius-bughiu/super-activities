namespace Super.Cli.Xaml;

internal enum TextKind { Literal, VisualBasic, CSharp, Type, Markup, Null }

/// <summary>One value of the XAML object tree, without designer data and without the way the file spells it.</summary>
internal abstract class XamlValue
{
    /// <summary>The x:Key in a dictionary.</summary>
    internal XamlText? Key { get; set; }
    internal int Line { get; init; }
}

// text: The text as the file has it. An expression has no brackets.
// type: The type of the element around the text, or null where the file leaves it to the property.
// canonical: What to compare, if the text alone does not say it. A prefix can stand for another namespace.
internal sealed class XamlText(TextKind kind, string text, XamlTypeName? type = null, string? canonical = null) : XamlValue
{
    internal TextKind Kind => kind;
    internal string Text => text;
    internal XamlTypeName? Type => type;
    /// <summary>The text names several types.</summary>
    internal bool IsList { get; init; }
    /// <summary>An attribute with the same text cannot mean this type, such as a number for a property that takes any object.</summary>
    internal bool HasOwnType { get; init; }
    /// <summary>
    /// The namespaces of the prefixes in the text. It can be the name of a type, as in Kind="local:Order", and only the type
    /// of the property says so. The same text is then another type if the prefix stands for another namespace.
    /// </summary>
    internal IReadOnlyList<string> Namespaces { get; init; } = [];
    /// <summary>The property takes a string, so the text is certainly not the name of a type.</summary>
    internal bool IsString { get; set; }
    /// <summary>
    /// The element that says the same, if it is an activity such as a CSharpValue. In a list of activities it is a step. Null for
    /// the value of an argument.
    /// </summary>
    internal XamlObject? Element { get; set; }
    internal string Canonical => canonical ?? Source;
    /// <summary>The text as a key in a path, such as "mail", null or Int32 "1". Two different keys have two names.</summary>
    internal string Index => Verbatim is { } plain ? $"{(HasOwnType ? type!.Text + " " : "")}\"{plain}\"" : kind == TextKind.Null ? "null" : Canonical;
    internal bool IsExpression => kind is TextKind.VisualBasic or TextKind.CSharp;
    /// <summary>The same text in the notation of a workflow file. Only a Visual Basic expression has brackets.</summary>
    internal string Source => kind switch { TextKind.VisualBasic => $"[{text}]", TextKind.Null => "", _ => text };
    /// <summary>The value of a property that takes a text, where brackets are part of it. Null for null, a type or markup.</summary>
    internal string? Verbatim => kind is TextKind.Literal or TextKind.VisualBasic ? Canonical : null;
    internal XamlText WithType(XamlTypeName? other, bool own = false) => new(kind, text, other, canonical) { Key = Key, Line = Line, IsList = IsList, HasOwnType = own, Namespaces = Namespaces, IsString = IsString };
}

/// <summary>An x:Reference to an activity, a step or another object. Its name is only a label in the file, so the target counts.</summary>
internal sealed class XamlReference(string name) : XamlValue
{
    internal string Name { get; } = name;
    internal XamlObject? Target { get; set; }
    /// <summary>The name of the target for a reader.</summary>
    internal string Label { get; set; } = name;
}

internal sealed class XamlMember(string key, string name, bool isDictionary = false)
{
    /// <summary>Tells members of different owners apart. Equal to the name for a property of the object itself.</summary>
    internal string Key => key;
    internal string Name => name;
    internal List<XamlValue> Items { get; } = [];
    /// <summary>
    /// The entries have keys and no order. False for a list, where the loader ignores a key, and also for a property of a
    /// package that this tool does not know.
    /// </summary>
    internal bool IsDictionary => isDictionary;
}

internal sealed class XamlObject(XamlTypeName type) : XamlValue
{
    internal const string Content = "";
    internal const string TypeArguments = "x:TypeArguments";
    private readonly Dictionary<string, XamlMember> _members = new(StringComparer.Ordinal);

    internal XamlTypeName Type => type;
    /// <summary>The text of an attribute, such as {ui:Text Key=Title}. It is a value and never an activity.</summary>
    internal bool IsMarkup { get; init; }
    /// <summary>The x:Name that references use.</summary>
    internal string? Name { get; set; }
    internal string? IdRef { get; set; }
    internal string? Annotation { get; set; }
    /// <summary>The name for a reader. In a package, a property with this name can hold any value.</summary>
    internal string Label => (type.IsActivityType ? Text("Name")?.Text : null) ?? type.Text;
    /// <summary>The object in the file. The values of an activity have a copy of an object with activities inside, without them.</summary>
    internal XamlObject Original { get => field ?? this; init; }
    internal List<XamlMember> Members { get; } = [];

    internal XamlMember? Member(string key) => _members.GetValueOrDefault(key);

    /// <summary>The text of a member that holds one text, or null.</summary>
    internal XamlText? Text(string key) => Member(key) is { Items: [XamlText text] } ? text : null;

    internal XamlMember Add(string key, string name, bool isDictionary = false)
    {
        if (_members.TryGetValue(key, out var member)) return member;
        _members[key] = member = new(key, name, isDictionary || XamlObjectReader.IsDictionary(type, key));
        Members.Add(member);
        return member;
    }

    internal void RemoveEmpty() => Members.RemoveAll(member => member.Items.Count == 0 && _members.Remove(member.Key));
}
