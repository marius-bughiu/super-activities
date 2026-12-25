using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Super.Cli.Xaml;

/// <summary>
/// Reads a XAML file into objects, members and texts without loading any type. Two files that a XAML reader
/// loads as the same objects give the same tree. Layout data of the designer is left out.
/// </summary>
internal sealed class XamlObjectReader
{
    private const string Presentation = "http://schemas.microsoft.com/netfx/2009/xaml/activities/presentation";
    private const string Presentation2010 = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XName Ignorable = XNamespace.Get(Compatibility) + "Ignorable";
    private const int MaxNamespace = 2_000, MaxTypes = 64 * 1024 * 1024, MaxMarkup = 100_000;
    private const string UiPath = "http://schemas.uipath.com/workflow/activities", UiAutomation = UiPath + "/uix";

    // Attached properties with positions, sizes and expanded containers.
    private static readonly HashSet<string> Layout = new(StringComparer.Ordinal)
    {
        "VirtualizedContainerService.HintSize", "WorkflowViewStateService.ViewState", "WorkflowViewState.ViewStateManager"
    };
    // UI Automation stores these for the designer next to the selectors.
    private static readonly HashSet<string> Capture = new(StringComparer.Ordinal)
    {
        "DesignTimeRectangle", "DesignTimeScaleFactor", "InformativeScreenshot", "IconBase64", "ContentHash"
    };
    private static readonly HashSet<string> Arguments = new(StringComparer.Ordinal) { "InArgument", "OutArgument", "InOutArgument" };

    // The prefixes in scope. Asking LINQ to XML for each name would search all ancestors again.
    private readonly Dictionary<string, Stack<string>> _prefixes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _namespaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XamlObject> _names = new(StringComparer.Ordinal);
    private readonly List<XamlReference> _references = [];
    // The namespaces that mc:Ignorable lists here or further outside, and the ones of the designer in use that it does not list.
    private readonly List<string> _ignorable = [];
    private readonly SortedSet<string> _exposed = new(StringComparer.Ordinal);
    private long _types;
    private int _markup;

    internal static XamlObject Read(string text)
    {
        XElement root;
        try { root = new XamlSource(text).Root; }
        catch (XmlException)
        {
            // XML exceptions can quote an expression or an attribute.
            throw new InvalidDataException("Invalid or unsupported XML.");
        }
        var reader = new XamlObjectReader();
        var result = reader.ReadObject(root, preserve: false);
        foreach (var reference in reader._references) reference.Target = reader._names.GetValueOrDefault(reference.Name);
        // A robot has no designer and does not load such a file.
        foreach (string ns in reader._exposed) result.Add("not ignorable", "Not in mc:Ignorable").Items.Add(new XamlText(TextKind.Literal, ns) { Line = result.Line });
        return result;
    }

    private XamlObject ReadObject(XElement element, bool preserve)
    {
        Open(element);
        if (element.Attribute(XNamespace.Xml + "space") is { } space) preserve = space.Value == "preserve";
        // It calls itself for each level of the file. What does not need that is in the methods below, which keeps the stack small.
        var set = new List<(string Key, string Name)>();
        var result = ReadAttributes(element, set);
        bool isContent = false;
        foreach (var (value, child) in Content(element, preserve))
        {
            if (child != null && IsMember(child.Name))
            {
                ReadMember(result, set, element, child, preserve);
                isContent &= IsDesigner(child.Name.NamespaceName);
                continue;
            }
            var content = ContentOf(result);
            // Content behind another property sets it again.
            if (!isContent) set.Add((content.Key, content.Name));
            isContent = true;
            content.Items.Add(child == null ? Meaning(result.Type, content.Key, ParseContent(value!, LineOf(element))) : Simplify(ReadObject(child, preserve)));
        }
        MarkFaults(result, set);
        MarkStrings(result);
        Close(element);
        return result;
    }

    // set: Gets the names of all members.
    private XamlObject ReadAttributes(XElement element, List<(string Key, string Name)> set)
    {
        var type = XamlTypeName.Of(element.Name.NamespaceName, element.Name.LocalName);
        Count(type.Key);
        Expose(element.Name.NamespaceName);
        var result = new XamlObject(type) { Line = LineOf(element) };
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name == XNamespace.Xml + "space" || IsLayout(element, attribute.Name)) continue;
            if (attribute.Name != Ignorable) AddMember(result, set, attribute.Name.NamespaceName, attribute.Name.LocalName, [attribute.Value], LineOf(attribute), attribute: true);
            // Studio lists the prefixes of the designer. A package can add others, whose elements then need not be known.
            else if (Ignored(attribute).Where(ns => !IsDesigner(ns) && !IsDebugger(ns)).Distinct().Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } others)
                result.Add("mc:Ignorable", "mc:Ignorable").Items.Add(new XamlText(TextKind.Literal, string.Join(' ', others)) { Line = LineOf(attribute) });
        }
        return result;
    }

    // A merge can leave a file that does not load, although each of its values is an old one. No member of a file has a space in its key.
    private void MarkFaults(XamlObject result, List<(string Key, string Name)> set)
    {
        // An empty element sets nothing, such as <Sequence.Variables />.
        result.RemoveEmpty();
        foreach (string name in set.GroupBy(member => member.Key, member => member.Name).Where(names => names.Skip(1).Any()).Select(names => names.First()).Order(StringComparer.Ordinal))
            result.Add("set twice", "Set twice").Items.Add(new XamlText(TextKind.Literal, name) { Line = result.Line });
        if (result.Name != null && !_names.TryAdd(result.Name, result))
            result.Add("used name", "x:Name of another object").Items.Add(new XamlText(TextKind.Literal, result.Name) { Line = result.Line });
    }

    // Neither a String nor a type of .NET with strings only takes the name of a type here. The reader has read TargetType as one
    // already. A property that a package attaches can still take one.
    private static void MarkStrings(XamlObject value)
    {
        string? types = value.Text(XamlObject.TypeArguments)?.Canonical;
        bool strings = value.Type.Key == XamlTypeName.String || value.Type.IsActivityType && types is null or XamlTypeName.String;
        foreach (var member in value.Members.Where(member => !member.Key.StartsWith('{')))
            foreach (var item in member.Items)
            {
                if (strings && item is XamlText text) text.IsString = true;
                if (item.Key != null && (strings || member.IsDictionary && types?.StartsWith(XamlTypeName.String + ",", StringComparison.Ordinal) != false)) item.Key.IsString = true;
            }
    }

    private static XamlMember ContentOf(XamlObject value) => value.Add(ContentMember(value.Type), ContentMember(value.Type) is { Length: > 0 } name ? name : "content");

    private void Open(XElement element)
    {
        foreach (var attribute in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
        {
            // It becomes a part of the name of each type.
            if (attribute.Value.Length > MaxNamespace) throw new InvalidDataException("A namespace has more than 2,000 characters.");
            if (!_prefixes.TryGetValue(Prefix(attribute), out var scope)) _prefixes[Prefix(attribute)] = scope = new();
            scope.Push(attribute.Value);
        }
        if (element.Attribute(Ignorable) is { } list) _ignorable.AddRange(Ignored(list));
    }

    private void Close(XElement element)
    {
        if (element.Attribute(Ignorable) is { } list) _ignorable.RemoveRange(_ignorable.Count - Ignored(list).Length, Ignored(list).Length);
        foreach (var attribute in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration)) _prefixes[Prefix(attribute)].Pop();
    }

    private string[] Ignored(XAttribute list) =>
        [.. list.Value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(prefix => Namespace(prefix) ?? prefix)];

    private static string Prefix(XAttribute declaration) => declaration.Name.Namespace == XNamespace.None ? "" : declaration.Name.LocalName;

    private void ReadMember(XamlObject owner, List<(string Key, string Name)> set, XElement element, XElement property, bool preserve)
    {
        Open(property);
        foreach (var attribute in property.Attributes())
        {
            // No reader of XAML accepts one here, not even xml:space or a namespace. So the file must not look like the one that loads.
            string key = $"{property.Name} {attribute.Name}", name = attribute.IsNamespaceDeclaration && attribute.Name != "xmlns" ? "xmlns:" + attribute.Name.LocalName : attribute.Name.LocalName;
            Count(key);
            owner.Add(key, $"{property.Name.LocalName}.{name}").Items.Add(new XamlText(TextKind.Literal, attribute.Value) { Line = LineOf(attribute) });
        }
        if (IsLayout(element, property.Name))
        {
            Close(property);
            return;
        }
        var items = Content(property, preserve).Select(part => part.Child == null ? (object)part.Text! : Simplify(ReadObject(part.Child, preserve))).ToArray();
        AddMember(owner, set, property.Name.NamespaceName, property.Name.LocalName, items, LineOf(property), attribute: false);
        Close(property);
    }

    /// <summary>The texts and child elements. White space follows the rules of XAML. Comments do not split a text.</summary>
    private static IEnumerable<(string? Text, XElement? Child)> Content(XElement element, bool preserve)
    {
        var text = new StringBuilder();
        bool begun = false;
        foreach (var node in element.Nodes())
        {
            if (node is XText part) text.Append(part.Value);
            if (node is not XElement child) continue;
            if (Take(end: IsMember(child.Name)) is { } before) yield return (before, null);
            yield return (null, child);
            begun |= !IsMember(child.Name);
        }
        if (Take(end: true) is { } after) yield return (after, null);

        // Between a text and an object one space stays.
        string? Take(bool end)
        {
            string value = text.ToString();
            text.Clear();
            if (value.AsSpan().Trim(" \t\r\n").IsEmpty && !(preserve && value.Length > 0 && !element.HasElements)) return null;
            if (preserve) return value;
            string words = string.Join(' ', value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            return $"{(begun && value[0] != words[0] ? " " : "")}{words}{(!end && value[^1] != words[^1] ? " " : "")}";
        }
    }

    // set: Gets the name of the member. items: A string is the text of an attribute or of an element. Any other item is a value.
    private void AddMember(XamlObject owner, List<(string Key, string Name)> set, string ns, string local, object[] items, int line, bool attribute)
    {
        Expose(ns);
        int dot = local.IndexOf('.');
        if (ns == XamlTypeName.Xaml && dot < 0)
        {
            string directive = "x:" + local;
            // This one type says that both names are the same.
            if (local == "Name" && owner.Type is { IsXaml: true, Text: "Property" }) Add("Name", "Name");
            // Any other object can be a key too. It then stays a member.
            else if (local == "Key" && owner.Key == null && items is [var item] && (item is string key ? Parse(key) : item) is XamlText index) owner.Key = index;
            // A file with any other text does not load.
            else if (local == "Name" && owner.Name == null && items is [string label] && XamlTypeName.IsName(label)) owner.Name = label;
            else if (local == "TypeArguments" && items is [string types])
                owner.Add(XamlObject.TypeArguments, local).Items.Add(TypeText(types, line, list: true) ?? new XamlText(TextKind.Literal, types) { Line = line });
            else Add(directive, directive);
            if (local is "Key" or "Name" or "TypeArguments") set.Add((directive + " directive", directive));
            return;
        }
        if (dot >= 0)
        {
            // <Assign.To> and To="" are the same property. Any other owner attaches one.
            var type = XamlTypeName.Of(ns, local[..dot]);
            string property = local[(dot + 1)..];
            if (type.Key == owner.Type.Key) Add(property, property);
            else if (IsDesigner(ns) && local == "WorkflowViewState.IdRef") owner.IdRef = Text(items)?.Trim();
            else if (IsDesigner(ns) && local == "Annotation.AnnotationText" && owner.Annotation == null && Text(items) is { } note) owner.Annotation = note;
            else Add(type.Key + "." + property, local);
        }
        else if (ns.Length == 0) Add(local, local);
        else Add($"{{{ns}}}{local}", local);

        void Add(string key, string display)
        {
            Count(key);
            var member = owner.Add(key, display);
            set.Add((key, display));
            foreach (var item in items) member.Items.Add(item as XamlValue ?? (HoldsType(owner.Type, key, (string)item) ? TypeText((string)item, line, isMember: key == "Member") : null) ?? Meaning(owner.Type, key, Parse((string)item)));
        }
        XamlValue Parse(string text) => attribute ? ParseAttribute(text, line) : ParseContent(text, line);
        static string? Text(object[] items) => items is [string text] ? text : items is [XamlText value] ? value.Text : null;
    }

    // Members whose text is the name of a type or of its member, such as the signature of an argument. The prefix then
    // stands for a namespace. In any other text, such as a message, it is only text. The loader skips spaces around the name of
    // a type, but it finds no member with a space in its name.
    private static bool HoldsType(XamlTypeName owner, string member, string text) => owner.IsXaml
        ? member is "Type" or "TypeName" or "MemberType" || member == "Member" && text.AsSpan(text.LastIndexOf('.') + 1).IndexOfAny(" \t\r\n") < 0
        : owner is { IsActivityType: true, Text: "InvokeMethod" } && member == "TargetType";

    /// <summary>Whether a property of a UI target only serves the designer.</summary>
    internal static bool IsCapture(string? property) => property != null && Capture.Contains(property);

    private static bool IsMember(XName name) => name.LocalName.Contains('.')
        || name.NamespaceName == XamlTypeName.Xaml && name.LocalName is "Key" or "Name" or "TypeArguments" or "Members" or "Class" or "ClassAttributes" or "Arguments";

    // Only the namespaces of these assemblies. A package can have a type with the same name.
    private static bool IsDesigner(string ns) => ns is Presentation or Presentation2010
        || ns.Split(";assembly=") is [var name, "System.Activities.Presentation"] && (name + ".").StartsWith("clr-namespace:System.Activities.Presentation.", StringComparison.Ordinal);

    private static bool IsDebugger(string ns) => ns is "http://schemas.microsoft.com/netfx/2010/xaml/activities/debugger"
        or "clr-namespace:System.Activities.Debugger.Symbol;assembly=System.Activities" or "clr-namespace:System.Activities.Debugger.Symbol;assembly=UiPath.Workflow";

    /// <summary>Whether an XML namespace gives no imports to an expression: the ones of XAML and of the designer.</summary>
    internal static bool HasNoImports(string ns) => ns is XamlTypeName.Xaml or XamlTypeName.Activities or Compatibility || IsDesigner(ns) || IsDebugger(ns);

    private void Expose(string ns)
    {
        if (IsDesigner(ns) && !_ignorable.Contains(ns)) _exposed.Add(ns);
    }

    private bool IsLayout(XElement owner, XName name)
    {
        var (type, local) = (owner.Name, name.LocalName);
        if (Layout.Contains(local) && IsDesigner(name.NamespaceName))
        {
            Expose(name.NamespaceName);
            return true;
        }
        // The line table of the debugger.
        if (local == "DebugSymbol.Symbol" && IsDebugger(name.NamespaceName)) return true;
        // A property of the object itself. A package can attach another one with the same name.
        string? property = name.Namespace == XNamespace.None ? local
            : name.Namespace == type.Namespace && local.StartsWith(type.LocalName + ".", StringComparison.Ordinal) ? local[(type.LocalName.Length + 1)..] : null;
        // The serializer writes how much memory a list had reserved.
        return property == "Capacity" && XamlTypeName.Of(type.NamespaceName, type.LocalName).Key == XamlTypeName.List || type.NamespaceName == UiAutomation && IsCapture(property);
    }

    /// <summary>Whether a property certainly holds a dictionary, whose entries have no order.</summary>
    internal static bool IsDictionary(XamlTypeName type, string member) => member switch
    {
        XamlObject.Content => type.Key is XamlTypeName.Dictionary or XamlTypeName.SortedDictionary,
        "Cases" => type is { IsActivityType: true, Text: "Switch" or "FlowSwitch" },
        "Arguments" => type.Text is "InvokeWorkflowFile" or "InvokeCode" && (type.Key.StartsWith($"{{{UiPath}}}", StringComparison.Ordinal)
            || type.Key.StartsWith("{clr-namespace:UiPath.Core.Activities;assembly=UiPath.", StringComparison.Ordinal)),
        _ => false
    };

    // The default member of the types in System.Activities. Content of any other type stays unnamed.
    internal static string ContentMember(XamlTypeName type) => !type.IsActivityType ? XamlObject.Content : type.Text switch
    {
        "Activity" or "ActivityBuilder" => "Implementation",
        "Sequence" => "Activities",
        "Flowchart" => "Nodes",
        "StateMachine" => "States",
        "Parallel" or "Pick" => "Branches",
        "Switch" or "FlowSwitch" => "Cases",
        "FlowStep" or "PickBranch" or "Catch" or "InvokeAction" => "Action",
        "While" or "DoWhile" or "ForEach" or "ParallelForEach" or "NoPersistScope" or "TransactionScope" or "CompensableActivity" or "CancellationScope" or "HandleScope" => "Body",
        "ActivityAction" or "ActivityFunc" => "Handler",
        "InArgument" or "OutArgument" or "InOutArgument" => "Expression",
        "InvokeMethod" => "Parameters",
        "InvokeDelegate" => "Delegate",
        "InvokeFunc" => "Func",
        "DelegateArgumentValue" or "DelegateArgumentReference" => "DelegateArgument",
        "New" => "Arguments",
        "NewArray" => "Bounds",
        "IndexerReference" or "ValueTypeIndexerReference" or "MultidimensionalArrayItemReference" => "Indices",
        "AddToCollection" or "RemoveFromCollection" or "ExistsInCollection" or "ClearCollection" => "Collection",
        "Throw" => "Exception",
        "WriteLine" => "Text",
        "Delay" => "Duration",
        "Literal" => "Value",
        // A text inside a VisualBasicValue is no code. It means the same as the text of an argument.
        "CSharpValue" or "CSharpReference" => "ExpressionText",
        _ => XamlObject.Content
    };

    /// <summary>Whether an activity only computes a value. It can stand in an argument, in a property and also between other activities.</summary>
    internal static bool IsExpression(XamlTypeName type) =>
        type is { IsActivityType: true, Text: "Literal" or "VisualBasicValue" or "VisualBasicReference" or "CSharpValue" or "CSharpReference" };

    // Only the owner says that a text is code, or that brackets are a part of it.
    private static XamlValue Meaning(XamlTypeName owner, string member, XamlValue item)
    {
        if (!IsExpression(owner) || member is not ("ExpressionText" or "Value") || item is not XamlText { Verbatim: { } plain } text) return item;
        var kind = owner.Text[0] switch { 'V' => TextKind.VisualBasic, 'C' => TextKind.CSharp, _ => TextKind.Literal };
        return kind == text.Kind && kind == TextKind.Literal ? item : new XamlText(kind, plain) { Line = text.Line, Namespaces = text.Namespaces };
    }

    private string? Namespace(string prefix) => _prefixes.TryGetValue(prefix, out var scope) && scope.TryPeek(out string? ns) ? ns : null;

    private XamlValue ParseAttribute(string text, int line)
    {
        if (!text.StartsWith('{')) return ParseContent(text, line);
        // The braces only say that the rest is a text. An argument reads it like any other.
        if (text.StartsWith("{}", StringComparison.Ordinal)) return ParseContent(text[2..], line);
        var markup = MarkupExtension.Parse(text, MaxMarkup - _markup);
        _markup += markup?.Values ?? 0;
        // Without a meaning the text is all there is to compare.
        return (markup == null ? null : ReadMarkup(markup, line)) ?? new XamlText(TextKind.Markup, text) { Line = line, Namespaces = Namespaces(text) };
    }

    // Markup says the same as an element with these members. Null if a reader of XAML does not accept it.
    private XamlValue? ReadMarkup(MarkupExtension markup, int line)
    {
        // The arguments of the type stand behind it, as in {local:Range(x:Int32) 1, 2}.
        string name = markup.Type, types = "";
        if (name.IndexOf('(') is > 0 and var open && name.EndsWith(')')) (name, types) = (name[..open], name[(open + 1)..^1]);
        if (XamlTypeName.Parse(name, Namespace) is not [var type]) return null;
        // For {local:Text} the loader first looks for the type TextExtension, and for an element <local:Text> it does so last.
        var result = new XamlObject(type.IsXaml ? type : new(type.Key + "Extension", type.Text + "Extension")) { IsMarkup = true, Line = line };
        if (name.Length < markup.Type.Length)
        {
            if (TypeText(types, line, list: true) is not { } arguments) return null;
            result.Add(XamlObject.TypeArguments, "TypeArguments").Items.Add(arguments);
        }
        // The property that the only argument of the constructor sets.
        string? only = !type.IsXaml || markup.Arguments.Count(argument => argument.Name == null) != 1 ? null : type.Text switch
        {
            "Type" or "TypeExtension" => "TypeName",
            // The member is written behind the type, as in {x:Static ui:Level.Info}.
            "Static" or "StaticExtension" => "Member",
            "Reference" => "Name",
            "Array" or "ArrayExtension" => "Type",
            _ => null
        };
        var set = new List<(string Key, string Name)>();
        foreach (var (argument, value) in markup.Arguments)
        {
            if ((value is MarkupExtension inner ? ReadMarkup(inner, line) : value) is not { } item) return null;
            if ((argument ?? only) is not { } member) result.Add("constructor arguments", "Arguments").Items.Add(item as XamlValue ?? ParseContent((string)item, line));
            else if (MemberName(member) is var (ns, local)) AddMember(result, set, ns, local, [item], line, attribute: false);
            else return null;
        }
        MarkFaults(result, set);
        return Simplify(result);
    }

    // A name such as Key, x:Key or ui:Level.Text. Null for any other text.
    private (string Namespace, string Local)? MemberName(string text)
    {
        int colon = text.IndexOf(':');
        string local = text[(colon + 1)..];
        if (local.Split('.', 3) is not { Length: 1 or 2 } parts || !parts.All(XamlTypeName.IsName)) return null;
        if (colon < 0) return ("", local);
        // The type arguments belong to the name of the type.
        return colon == 0 || Namespace(text[..colon]) is not { } ns || ns == XamlTypeName.Xaml && local == "TypeArguments" ? null : (ns, local);
    }

    private XamlReference Reference(string name, int line)
    {
        var reference = new XamlReference(name) { Line = line };
        _references.Add(reference);
        return reference;
    }

    // list: Whether the text can name several types.
    // isMember: Whether it names a member of a type.
    private XamlText? TypeText(string text, int line, bool list = false, bool isMember = false)
    {
        if (XamlTypeName.Parse(text, Namespace) is not { } types || types.Count > 1 && !list || list && text.Contains('+')) return null;
        string canonical = isMember ? XamlTypeName.MemberKey(types[0].Key) : string.Join(",", types.Select(type => type.Key));
        Count(canonical);
        return new(TextKind.Type, string.Join(", ", types.Select(type => type.Text)), canonical: canonical) { Line = line, IsList = types.Count > 1 };
    }

    // Each type has its full namespace here. A small file can name a long one very often.
    private void Count(string type)
    {
        if ((_types += type.Length) > MaxTypes) throw new InvalidDataException("The namespaces of all types together have more than 64 million characters.");
    }

    // The value of a member, and not the type with the same name.
    private static XamlText Static(XamlText member) => new(TextKind.Type, member.Text, canonical: "x:Static " + member.Canonical) { Line = member.Line };

    // Studio stores a Visual Basic expression in brackets. With a space around them it is an ordinary text. A property that takes a
    // text can have brackets in it too, and only the type of the property tells the two apart. So all white space inside counts.
    private XamlText ParseContent(string text, int line) => text.Length >= 2 && text[0] == '[' && text[^1] == ']'
        ? new XamlText(TextKind.VisualBasic, text[1..^1]) { Line = line } : new XamlText(TextKind.Literal, text) { Line = line, Namespaces = Namespaces(text) };

    // One namespace for each prefix. Several assemblies of .NET can lead to the same type, but only for the names that exist.
    // With one other name behind the prefix, the namespace counts as it is.
    private IReadOnlyList<string> Namespaces(string text)
    {
        List<string> result = [];
        Dictionary<string, int>? known = null;
        for (int colon = text.IndexOf(':'); colon >= 0; colon = text.IndexOf(':', colon + 1))
        {
            int start = colon, end = colon + 1;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '.' or '-')) start--;
            if (start == colon || end == text.Length || !char.IsLetter(text[end]) && text[end] != '_') continue;
            string prefix = text[start..colon];
            if (Namespace(prefix) is not { } ns) continue;
            bool again = (known ??= new(StringComparer.Ordinal)).TryGetValue(prefix, out int index);
            if (again && result[index] == ns) continue;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
            string name = XamlTypeName.Namespace(ns, text[(colon + 1)..end]);
            if (!again)
            {
                // Many texts can have the same namespace.
                if (!_namespaces.TryGetValue(name, out string? shared)) _namespaces.Add(shared = name);
                known[prefix] = result.Count;
                result.Add(shared);
            }
            else if (name == ns) result[index] = ns;
        }
        return result;
    }

    /// <summary>Turns objects that only wrap one text into this text, because an attribute can hold the same.</summary>
    private XamlValue Simplify(XamlObject value)
    {
        var simple = Unwrap(value);
        if (simple == null) return value;
        simple.Key = value.Key;
        if (simple is XamlText text && IsExpression(value.Type)) text.Element = value;
        return simple;
    }

    private XamlValue? Unwrap(XamlObject value)
    {
        var type = value.Type;
        // A text has no place for either of them. Another place can use an object with a name.
        if (value.Annotation != null || value.Name != null) return null;
        if (type.IsXaml)
        {
            return type.Text switch
            {
                "Null" or "NullExtension" when value.Members.Count == 0 => new XamlText(TextKind.Null, "") { Line = value.Line },
                "Reference" when value.Members is [{ Key: "Name" or XamlObject.Content, Items: [XamlText { Verbatim: { } name }] }] => Reference(name, value.Line),
                "Type" or "TypeExtension" when value.Members is [{ Key: "Type" or "TypeName", Items: [XamlText { Kind: TextKind.Type } name] }] => name.WithType(null),
                "Static" or "StaticExtension" when value.Members is [{ Key: "Member", Items: [XamlText { Kind: TextKind.Type } member] }] => Static(member),
                _ => null
            };
        }
        var others = value.Members.Where(member => member.Key != XamlObject.TypeArguments).ToArray();
        // An attribute is a text. Only a property with this very type turns it into a number.
        if (type.IsPrimitive && value.Member(XamlObject.TypeArguments) == null && others is [] or [{ Key: XamlObject.Content, Items: [XamlText { Verbatim: not null }] }])
            return Literal(others is [{ Items: [XamlText content] }] ? content : new(TextKind.Literal, "") { Line = value.Line }, type, own: type.Text != "String");
        // The types below have one type argument. With another number of them they do not load.
        if (!type.IsActivityType || value.Text(XamlObject.TypeArguments) is not { Kind: TextKind.Type, IsList: false } only) return null;
        var argument = new XamlTypeName(only.Canonical, only.Text);
        var full = type.With([argument]);
        if (type.Text is "VisualBasicValue" or "VisualBasicReference" or "CSharpValue" or "CSharpReference")
        {
            if (others is not ([] or [{ Key: "ExpressionText", Items: [XamlText { IsExpression: true }] }])) return null;
            // A reference is a place to write to. Outside of an output argument no attribute means one.
            return new XamlText(type.Text[0] == 'V' ? TextKind.VisualBasic : TextKind.CSharp, others is [{ Items: [XamlText code] }] ? code.Text : "", full)
            {
                Line = value.Line, HasOwnType = type.Text.EndsWith("Reference", StringComparison.Ordinal)
            };
        }
        if (type.Text == "Literal" && others is [{ Key: "Value", Items: [XamlText literal] }]) return Literal(literal, full, own: false);
        if (Arguments.Contains(type.Text))
        {
            if (others.Length == 0) return new XamlText(TextKind.Null, "", full) { Line = value.Line };
            if (others is [{ Key: "Expression", Items: [XamlText inner] }])
            {
                // The expression repeats the type, and an output holds a reference. A file where the two differ does not load, but
                // it is not equal either.
                string[] fitting = type.Text == "InArgument" ? ["Literal", "VisualBasicValue", "CSharpValue"] : ["VisualBasicReference", "CSharpReference"];
                bool fits = inner.Type == null || fitting.Any(name => XamlTypeName.Of(XamlTypeName.Activities, name).With([argument]).Key == inner.Type.Key);
                return inner.WithType(fits ? full : new($"{full.Key}({inner.Type!.Key})", $"{full.Text} with {inner.Type.Text}"), own: !fits);
            }
        }
        return null;

        // Brackets are only text here.
        static XamlText Literal(XamlText text, XamlTypeName type, bool own) => text.Kind == TextKind.VisualBasic
            ? new(TextKind.Literal, text.Canonical, type) { Line = text.Line, HasOwnType = own, Namespaces = text.Namespaces } : text.WithType(type, own);
    }

    private static int LineOf(IXmlLineInfo source) => source.LineNumber;
}
