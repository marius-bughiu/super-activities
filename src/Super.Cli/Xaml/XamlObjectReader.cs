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
    private const string UiAutomation = "http://schemas.uipath.com/workflow/activities/uix";

    // Attached properties with positions, sizes, expanded containers and the line table of the debugger.
    private static readonly HashSet<string> Layout = new(StringComparer.Ordinal)
    {
        "VirtualizedContainerService.HintSize", "WorkflowViewStateService.ViewState", "WorkflowViewState.ViewStateManager", "DebugSymbol.Symbol"
    };
    // UI Automation stores these for the designer next to the selectors.
    private static readonly HashSet<string> Capture = new(StringComparer.Ordinal)
    {
        "DesignTimeRectangle", "DesignTimeScaleFactor", "InformativeScreenshot", "IconBase64", "ContentHash"
    };
    private static readonly HashSet<string> Arguments = new(StringComparer.Ordinal) { "InArgument", "OutArgument", "InOutArgument" };

    // The prefixes in scope. Asking LINQ to XML for each name would search all ancestors again.
    private readonly Dictionary<string, Stack<string>> _prefixes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XamlObject> _names = new(StringComparer.Ordinal);
    private readonly List<XamlReference> _references = [];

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
        return result;
    }

    private XamlObject ReadObject(XElement element, bool preserve)
    {
        Open(element);
        if (element.Attribute(XNamespace.Xml + "space") is { } space) preserve = space.Value == "preserve";

        var result = new XamlObject(XamlTypeName.Of(element.Name.NamespaceName, element.Name.LocalName)) { Line = LineOf(element) };
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace == XNamespace.Xml && attribute.Name.LocalName == "space") continue;
            if (IsLayout(element, attribute.Name)) continue;
            AddMember(result, attribute.Name, [attribute.Value], LineOf(attribute), attribute: true);
        }
        foreach (var (value, child) in Content(element, preserve))
        {
            if (child == null) ContentOf(result).Items.Add(ParseContent(value!, LineOf(element)));
            else if (IsMember(child.Name)) ReadMember(result, element, child, preserve);
            else ContentOf(result).Items.Add(Simplify(ReadObject(child, preserve)));
        }
        if (result.Name != null) _names.TryAdd(result.Name, result);

        Close(element);
        return result;
    }

    private static XamlMember ContentOf(XamlObject value) => value.Add(ContentMember(value.Type), ContentMember(value.Type) is { Length: > 0 } name ? name : "content");

    private void Open(XElement element)
    {
        foreach (var attribute in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
        {
            if (!_prefixes.TryGetValue(Prefix(attribute), out var scope)) _prefixes[Prefix(attribute)] = scope = new();
            scope.Push(attribute.Value);
        }
    }

    private void Close(XElement element)
    {
        foreach (var attribute in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration)) _prefixes[Prefix(attribute)].Pop();
    }

    private static string Prefix(XAttribute declaration) => declaration.Name.Namespace == XNamespace.None ? "" : declaration.Name.LocalName;

    private void ReadMember(XamlObject owner, XElement element, XElement property, bool preserve)
    {
        if (IsLayout(element, property.Name)) return;
        if (property.Attribute(XNamespace.Xml + "space") is { } space) preserve = space.Value == "preserve";
        Open(property);
        var items = Content(property, preserve).Select(part => part.Child == null ? (object)part.Text! : Simplify(ReadObject(part.Child, preserve))).ToArray();
        // An empty element sets nothing, such as <Sequence.Variables />.
        if (items.Length > 0) AddMember(owner, property.Name, items, LineOf(property), attribute: false);
        Close(property);
    }

    /// <summary>The texts and child elements. White space follows the rules of XAML. Comments do not split a text.</summary>
    private static IEnumerable<(string? Text, XElement? Child)> Content(XElement element, bool preserve)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            if (node is XText part) text.Append(part.Value);
            if (node is not XElement child) continue;
            if (Take() is { } before) yield return (before, null);
            yield return (null, child);
        }
        if (Take() is { } after) yield return (after, null);

        string? Take()
        {
            string value = text.ToString();
            text.Clear();
            if (value.AsSpan().Trim(" \t\r\n").IsEmpty && !(preserve && value.Length > 0 && !element.HasElements)) return null;
            return preserve ? value : string.Join(' ', value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }
    }

    // items: A string is the text of an attribute or of an element. Any other item is a value.
    private void AddMember(XamlObject owner, XName name, object[] items, int line, bool attribute)
    {
        string local = name.LocalName, ns = name.NamespaceName;
        if (ns == XamlTypeName.Xaml)
        {
            if (local == "Key" && items is [var item]) owner.Key = (item is string key ? Parse(key) : item) as XamlText;
            else if (local == "Name" && items is [string label]) owner.Name = label;
            else if (local == "TypeArguments" && items is [string types])
                owner.Add(XamlObject.TypeArguments, "TypeArguments").Items.Add(TypeText(types, line) ?? new XamlText(TextKind.Literal, types) { Line = line });
            else Add("x:" + local, "x:" + local);
            return;
        }
        int dot = local.IndexOf('.');
        if (dot >= 0)
        {
            // <Assign.To> and To="" are the same property. Any other owner attaches one.
            var type = XamlTypeName.Of(ns, local[..dot]);
            string property = local[(dot + 1)..];
            if (type.Key == owner.Type.Key) Add(property, property);
            else if (IsDesigner(ns) && local == "WorkflowViewState.IdRef") owner.IdRef = Text(items)?.Trim();
            else if (IsDesigner(ns) && local == "Annotation.AnnotationText") owner.Annotation = Text(items);
            else Add(type.Key + "." + property, local);
        }
        else if (name.Namespace == XNamespace.None) Add(local, local);
        else Add($"{{{ns}}}{local}", local);

        void Add(string key, string display)
        {
            var member = owner.Add(key, display);
            foreach (var item in items) member.Items.Add(item as XamlValue ?? (HoldsType(owner.Type, key) ? TypeText((string)item, line) : null) ?? Parse((string)item));
        }
        XamlValue Parse(string text) => attribute ? ParseAttribute(text, line) : ParseContent(text, line);
        static string? Text(object[] items) => items is [string text] ? text : items is [XamlText value] ? value.Text : null;
    }

    // Members whose text is the name of a type or of its member, such as the signature of an argument. The prefix then
    // stands for a namespace. In any other text, such as a message, it is only text.
    private static bool HoldsType(XamlTypeName owner, string member) => owner.IsXaml ? member is "Type" or "TypeName" or "Member" or "MemberType"
        : owner is { IsActivityType: true, Text: "InvokeMethod" } && member == "TargetType";

    /// <summary>Whether a property of a UI target only serves the designer.</summary>
    internal static bool IsCapture(string? property) => property != null && Capture.Contains(property);

    private static bool IsMember(XName name) => name.LocalName.Contains('.')
        || name.NamespaceName == XamlTypeName.Xaml && name.LocalName is "Key" or "Name" or "TypeArguments" or "Members" or "Class" or "ClassAttributes" or "Arguments";

    private static bool IsDesigner(string ns) => ns is Presentation or Presentation2010
        || ns.StartsWith("clr-namespace:System.Activities.Presentation", StringComparison.Ordinal);

    private static bool IsLayout(XElement owner, XName name)
    {
        string ns = name.NamespaceName;
        if (ns == Compatibility) return true;
        if (Layout.Contains(name.LocalName))
            return IsDesigner(ns) || ns is "http://schemas.microsoft.com/netfx/2010/xaml/activities/debugger"
                || ns.StartsWith("clr-namespace:System.Activities.Debugger.Symbol", StringComparison.Ordinal);
        // The serializer writes how much memory a list had reserved.
        string property = name.LocalName[(name.LocalName.IndexOf('.') + 1)..];
        if (property == "Capacity" && owner.Name.NamespaceName.StartsWith("clr-namespace:System.Collections.Generic", StringComparison.Ordinal)) return true;
        return owner.Name.NamespaceName is UiAutomation && Capture.Contains(property);
    }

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
        "AddToCollection" or "RemoveFromCollection" or "ExistsInCollection" or "ClearCollection" => "Collection",
        "Throw" => "Exception",
        "WriteLine" => "Text",
        "Delay" => "Duration",
        "Literal" => "Value",
        _ => XamlObject.Content
    };

    private string? Namespace(string prefix) => _prefixes.TryGetValue(prefix, out var scope) && scope.TryPeek(out string? ns) ? ns : null;

    private XamlValue ParseAttribute(string text, int line)
    {
        if (!text.StartsWith('{')) return ParseContent(text, line);
        if (text.StartsWith("{}", StringComparison.Ordinal)) return new XamlText(TextKind.Literal, text[2..]) { Line = line };
        string inner = text.Trim();
        if (!inner.EndsWith('}')) return new XamlText(TextKind.Literal, text) { Line = line };
        var parts = inner[1..^1].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || XamlTypeName.Parse(parts[0], Namespace) is not [var type]) return new XamlText(TextKind.Markup, inner) { Line = line };
        string argument = parts.Length == 1 ? "" : parts[1].Trim();
        if (type.IsXaml && Markup(type.Text, argument, line) is { } known) return known;
        return new XamlText(TextKind.Markup, inner, canonical: $"{type.Key} {argument}") { Line = line };
    }

    // argument: Either the value alone or Name = value.
    private XamlValue? Markup(string extension, string argument, int line)
    {
        int equals = argument.IndexOf('=');
        if (equals >= 0) argument = argument[(equals + 1)..].Trim();
        if (argument.Length >= 2 && argument[0] is '\'' or '"' && argument[^1] == argument[0]) argument = argument[1..^1];
        switch (extension)
        {
            case "Null" or "NullExtension": return new XamlText(TextKind.Null, "") { Line = line };
            case "Reference": return Reference(argument, line);
            case "Type" or "TypeExtension": return TypeText(argument, line);
            // The member is written behind the type, as in {x:Static ui:Level.Info}.
            case "Static" or "StaticExtension": return TypeText(argument, line);
            default: return null;
        }
    }

    private XamlReference Reference(string name, int line)
    {
        var reference = new XamlReference(name) { Line = line };
        _references.Add(reference);
        return reference;
    }

    private XamlText? TypeText(string text, int line) => XamlTypeName.Parse(text, Namespace) is { } types
        ? new XamlText(TextKind.Type, string.Join(", ", types.Select(type => type.Text)), canonical: string.Join(",", types.Select(type => type.Key))) { Line = line }
        : null;

    // Studio stores a Visual Basic expression in brackets. A property that takes a text can have brackets in it too, and
    // only the type of the property tells the two apart. So all white space counts.
    private static XamlText ParseContent(string text, int line)
    {
        var trimmed = text.AsSpan().Trim();
        return trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']'
            ? new XamlText(TextKind.VisualBasic, trimmed[1..^1].ToString(), canonical: text) { Line = line } : new XamlText(TextKind.Literal, text) { Line = line };
    }

    /// <summary>Turns objects that only wrap one text into this text, because an attribute can hold the same.</summary>
    private XamlValue Simplify(XamlObject value)
    {
        var simple = Unwrap(value);
        if (simple == null) return value;
        simple.Key = value.Key;
        return simple;
    }

    private XamlValue? Unwrap(XamlObject value)
    {
        var type = value.Type;
        if (value.Annotation != null) return null;
        if (type.IsXaml)
        {
            return type.Text switch
            {
                "Null" or "NullExtension" => new XamlText(TextKind.Null, "") { Line = value.Line },
                "Reference" => Reference((value.Text("Name") ?? value.Text(XamlObject.Content))?.Text ?? "", value.Line),
                "Type" or "TypeExtension" or "Static" or "StaticExtension" when value.Members is [{ Items: [XamlText { Kind: TextKind.Type } name] }] => name.WithType(null),
                _ => null
            };
        }
        var arguments = value.Text(XamlObject.TypeArguments);
        var others = value.Members.Where(member => member.Key != XamlObject.TypeArguments).ToArray();
        if (type.IsPrimitive && others is [{ Key: XamlObject.Content, Items: [XamlText content] }]) return Literal(content, type);
        if (!type.IsActivityType) return null;
        if (type.Text is "VisualBasicValue" or "VisualBasicReference" or "CSharpValue" or "CSharpReference")
        {
            // Without its type argument it does not load.
            if (arguments == null || others is not ([] or [{ Items: [XamlText] }])) return null;
            var code = others is [{ Items: [XamlText { } source] }] ? source : null;
            return new XamlText(type.Text[0] == 'V' ? TextKind.VisualBasic : TextKind.CSharp, code?.Canonical ?? "", Argument()) { Line = value.Line };
        }
        if (type.Text == "Literal" && arguments != null && others is [{ Key: "Value", Items: [XamlText literal] }]) return Literal(literal, Argument());
        if (Arguments.Contains(type.Text))
        {
            var full = Argument() is { } argument ? type.With([argument]) : type;
            if (others.Length == 0) return new XamlText(TextKind.Null, "", full) { Line = value.Line };
            if (others is [{ Key: "Expression", Items: [XamlText inner] }])
            {
                // The expression repeats the type. A file where the two differ does not load, but it is not equal either.
                bool repeated = inner.Type == null || Argument() is not { } own || inner.Type.Key == own.Key;
                return inner.WithType(repeated ? full : full.With([inner.Type!]));
            }
        }
        return null;

        XamlTypeName? Argument() => arguments == null ? null : new(arguments.Canonical, arguments.Text);
        // Brackets are only text here.
        static XamlText Literal(XamlText text, XamlTypeName? type) => text.Kind == TextKind.VisualBasic
            ? new(TextKind.Literal, text.Canonical, type) { Line = text.Line } : text.WithType(type);
    }

    private static int LineOf(IXmlLineInfo source) => source.LineNumber;
}
