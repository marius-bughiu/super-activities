namespace Super.Cli.Xaml;

internal sealed record WorkflowArgument(string Name, string Direction, string Type, string TypeKey, IReadOnlyList<XamlMember> Properties, string? Annotation, int Line);
internal sealed record WorkflowVariable(string Name, string Type, string TypeKey, IReadOnlyList<XamlMember> Properties, string? Annotation, int Line);

/// <summary>
/// One activity, or another part of a workflow that Studio shows as a box: a case, a branch of an Else If, a
/// state, a transition or a step of a flowchart.
/// </summary>
internal sealed class WorkflowNode(XamlObject source, WorkflowNode? parent, string slot)
{
    internal XamlObject Source => source;
    internal WorkflowNode? Parent => parent;
    /// <summary>The property of the parent that holds the activity, or empty for the default one.</summary>
    internal string Slot => slot;
    internal string Type => source.Type.Text;
    internal string? IdRef => source.IdRef;
    internal int Line => source.Line;
    internal string? DisplayName { get; init; }
    internal List<XamlMember> Properties { get; } = [];
    internal List<WorkflowVariable> Variables { get; } = [];
    internal List<WorkflowNode> Children { get; } = [];
    /// <summary>The steps of a flowchart and the states of a state machine run in the order of their connections.</summary>
    internal bool IsGraph => source.Type is { IsActivityType: true, Text: "Flowchart" or "StateMachine" };

    /// <summary>The name for a reader. A step of a flowchart has the name of its activity.</summary>
    internal string Label => DisplayName ?? (Type == "FlowStep" ? Children.FirstOrDefault()?.Label : null) ?? Type;
}

/// <summary>
/// The activities, arguments and variables of one XAML file. It holds everything that the file says except the
/// layout, and depends on no command and no installed package. Unknown activity types are ordinary nodes.
/// </summary>
internal sealed class WorkflowTree
{
    private static readonly HashSet<string> NotActivities = new(StringComparer.Ordinal)
    {
        "Variable", "InArgument", "OutArgument", "InOutArgument", "DelegateInArgument", "DelegateOutArgument", "ActivityAction",
        "ActivityFunc", "Literal", "VisualBasicValue", "VisualBasicReference", "CSharpValue", "CSharpReference", "AssemblyReference",
        "RequiredArgumentAttribute", "OverloadGroupAttribute"
    };
    private readonly Dictionary<XamlObject, WorkflowNode> _nodes = [];
    private readonly List<XamlReference> _references = [];
    private readonly Dictionary<XamlObject, bool> _holders = [];

    internal string? Class { get; private set; }
    internal List<WorkflowArgument> Arguments { get; } = [];
    /// <summary>The namespaces that expressions can use without a prefix, and the assemblies that they can use.</summary>
    internal SortedSet<string> Imports { get; } = new(StringComparer.Ordinal);
    internal SortedSet<string> References { get; } = new(StringComparer.Ordinal);
    /// <summary>What the file sets on the workflow itself.</summary>
    internal List<XamlMember> Properties { get; } = [];
    internal string? Annotation { get; private set; }
    internal WorkflowNode? Root { get; private set; }
    /// <summary>All nodes in document order. A parent comes before its children.</summary>
    internal List<WorkflowNode> Nodes { get; } = [];

    internal WorkflowNode? Find(XamlReference reference) => reference.Target is { } target ? _nodes.GetValueOrDefault(target) : null;

    internal static WorkflowTree Parse(string text)
    {
        var tree = new WorkflowTree();
        var root = XamlObjectReader.Read(text);
        if (root.Type is not { IsActivityType: true, Text: "Activity" }) tree.Root = tree.Build(root, null, "", null);
        else tree.ReadWorkflow(root, text);
        foreach (var reference in tree._references)
            if (tree.Find(reference) is { } target) reference.Label = target.Label;
        return tree;
    }

    private void ReadWorkflow(XamlObject root, string text)
    {
        Annotation = root.Annotation;
        Class = root.Text("x:Class")?.Text;
        var defaults = new Dictionary<string, XamlMember>(StringComparer.Ordinal);
        string? owner = Class == null ? null : $"{{clr-namespace:{(Class.LastIndexOf('.') is > 0 and var dot ? Class[..dot] : "")}}}{Class[(Class.LastIndexOf('.') + 1)..]}.";
        foreach (var member in root.Members)
        {
            if (member.Key.EndsWith("}TextExpression.NamespacesForImplementation", StringComparison.Ordinal)) Imports.UnionWith(Strings(member.Items));
            else if (member.Key.EndsWith("}TextExpression.ReferencesForImplementation", StringComparison.Ordinal)) References.UnionWith(Strings(member.Items));
            else if (member.Name == "VisualBasic.Settings" && member.Items is [XamlText settings])
            {
                // An older form. The text only says that the XML namespaces are the imports.
                if (settings.Kind != TextKind.Null) Imports.UnionWith(ClrNamespaces(text));
            }
            else if (owner != null && member.Key.StartsWith(owner, StringComparison.Ordinal)) defaults[member.Key[owner.Length..]] = member;
            else if (member.Key is not ("x:Class" or "x:Members" or "Implementation")) Properties.Add(member);
        }
        foreach (var argument in root.Member("x:Members")?.Items.OfType<XamlObject>() ?? [])
        {
            string name = argument.Text("Name")?.Text ?? "";
            var type = argument.Text("Type");
            string direction = "Property", display = type?.Text ?? "", key = type?.Canonical ?? "";
            foreach (string kind in (string[])["In", "Out", "InOut"])
                if (display.StartsWith(kind + "Argument", StringComparison.Ordinal))
                    (direction, display) = (kind, display.EndsWith(')') ? display[(kind.Length + 9)..^1] : "Object");
            var properties = argument.Members.Where(member => member.Key is not ("Name" or "Type")).ToList();
            if (defaults.Remove(name, out var value))
            {
                var member = new XamlMember("Default", "Default");
                member.Items.AddRange(value.Items);
                properties.Add(member);
            }
            Arguments.Add(new(name, direction, display, key, properties, argument.Annotation, argument.Line));
        }
        Properties.AddRange(defaults.Values);

        var content = root.Member("Implementation")?.Items ?? [];
        foreach (var item in content)
            if (item is XamlObject activity && Root == null) Root = Build(activity, null, "", null);
            else
            {
                // Not a workflow that Studio writes. Keep the rest visible instead of dropping it.
                var rest = new XamlMember("Implementation", "Implementation");
                rest.Items.Add(item);
                Properties.Add(rest);
            }
    }

    private static IEnumerable<string> Strings(IEnumerable<XamlValue> items) => items.SelectMany(item => item switch
    {
        XamlText text => [text.Source],
        XamlObject { Type.Text: "AssemblyReference" } reference => [(reference.Text(XamlObject.Content) ?? reference.Text("Assembly"))?.Text ?? ""],
        XamlObject list => Strings(list.Member(XamlObject.Content)?.Items ?? []),
        _ => Enumerable.Empty<string>()
    });

    private static IEnumerable<string> ClrNamespaces(string text)
    {
        using var reader = System.Xml.XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')),
            new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        while (reader.MoveToNextAttribute())
            if (reader.NamespaceURI == "http://www.w3.org/2000/xmlns/" && reader.Value.StartsWith("clr-namespace:", StringComparison.Ordinal))
                yield return reader.Value["clr-namespace:".Length..].Split(';')[0];
    }

    private WorkflowNode Build(XamlObject source, WorkflowNode? parent, string slot, WorkflowNode? graph)
    {
        var node = new WorkflowNode(source, parent, slot) { DisplayName = source.Text("DisplayName")?.Source };
        _nodes.TryAdd(source, node);
        Nodes.Add(node);
        parent?.Children.Add(node);
        if (node.IsGraph) graph = node;
        foreach (var member in source.Members)
        {
            if (member.Key == "DisplayName" && node.DisplayName != null) continue;
            var rest = Split(source, member, node, member.Key == XamlObjectReader.ContentMember(source.Type) ? "" : member.Name, graph);
            if (rest.Items.Count > 0) node.Properties.Add(rest);
        }
        return node;
    }

    /// <summary>Moves activities, steps and variables out of a member and returns the values that remain.</summary>
    private XamlMember Split(XamlObject owner, XamlMember member, WorkflowNode node, string slot, WorkflowNode? graph)
    {
        var rest = new XamlMember(member.Key, member.Name);
        bool steps = node.IsGraph && member.Key is "Nodes" or "States";
        int index = 0, holders = member.Items.OfType<XamlObject>().Count(value => IsWrapper(value) && HoldsActivity(value));
        foreach (var item in member.Items)
        {
            if (item is XamlReference && steps) continue; // The step itself is written where another one leads to it.
            if (item is not XamlObject value)
            {
                if (item is XamlReference reference) _references.Add(reference);
                rest.Items.Add(item);
                continue;
            }
            if (member.Name == "Variables" && value.Type is { IsActivityType: true, Text: "Variable" })
            {
                var type = value.Text(XamlObject.TypeArguments);
                node.Variables.Add(new(value.Text("Name")?.Text ?? value.Name ?? "", type?.Text ?? "", type?.Canonical ?? "",
                    value.Members.Where(property => property.Key is not ("Name" or XamlObject.TypeArguments)).ToArray(), value.Annotation, value.Line));
            }
            else if (IsStep(value) && graph != null)
            {
                // The file nests each step into the first one that leads to it. This depends on the order of the
                // connections, so all steps belong to the flowchart here and a connection is a reference.
                Build(value, graph, "", graph);
                if (steps && node == graph) continue;
                var connection = new XamlReference(value.Name ?? "") { Target = value, Key = value.Key, Line = value.Line };
                _references.Add(connection);
                rest.Items.Add(connection);
                value.Key = null;
            }
            // A branch with its own condition is a node, or an activity could change the branch without a trace.
            else if (IsActivity(value, owner) || !IsWrapper(value) && HoldsActivity(value)) Build(value, node, slot, graph);
            else
            {
                // An ActivityAction, a list or a settings object. Its own values stay, and its activities move up.
                string place = holders < 2 || !HoldsActivity(value) ? slot : $"{(slot.Length == 0 ? member.Name : slot)}[{value.Key?.Source ?? $"{index++}"}]";
                var copy = new XamlObject(value.Type) { Key = value.Key, Name = value.Name, Annotation = value.Annotation, Line = value.Line };
                foreach (var part in value.Members)
                {
                    string inner = part.Key is "Handler" or XamlObject.Content ? place : place.Length == 0 ? part.Name : $"{place}.{part.Name}";
                    foreach (var left in Split(value, part, node, inner, graph) is { Items.Count: > 0 } kept ? kept.Items : []) copy.Add(part.Key, part.Name).Items.Add(left);
                }
                rest.Items.Add(copy);
            }
        }
        return rest;
    }

    /// <summary>An object that only carries activities for its owner. It has no meaning of its own.</summary>
    private static bool IsWrapper(XamlObject value) => value.Type.IsXaml || NotActivities.Contains(value.Type.Text)
        || value.Type.Key.StartsWith("{clr-namespace:System.Collections.", StringComparison.Ordinal);

    private bool HoldsActivity(XamlObject value)
    {
        if (_holders.TryGetValue(value, out bool known)) return known;
        return _holders[value] = value.Members.SelectMany(member => member.Items).OfType<XamlObject>()
            .Any(item => IsStep(item) || IsActivity(item, value) || HoldsActivity(item));
    }

    private static bool IsStep(XamlObject value) =>
        value.Type is { IsActivityType: true, Text: "FlowStep" or "FlowDecision" or "FlowSwitch" or "State" };

    // Studio gives each activity an ID and a display name. Files from other tools can lack both, so a standard
    // type and any object inside a standard container count without them.
    private static bool IsActivity(XamlObject value, XamlObject owner) => !NotActivities.Contains(value.Type.Text)
        && (value.IdRef != null || value.Member("DisplayName") != null || value.Type.IsActivityType || owner.Type.IsActivityType && !value.Type.IsXaml);
}
