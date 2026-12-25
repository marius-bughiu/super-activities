namespace Super.Cli.Xaml;

/// <summary>An argument or a variable.</summary>
internal abstract record WorkflowItem(XamlObject Source, string Name, string Type, string TypeKey, IReadOnlyList<XamlMember> Properties)
{
    internal string? Annotation => Source.Annotation;
    internal int Line => Source.Line;
}

internal sealed record WorkflowArgument(XamlObject Source, string Name, string Direction, string Type, string TypeKey, IReadOnlyList<XamlMember> Properties)
    : WorkflowItem(Source, Name, Type, TypeKey, Properties);
internal sealed record WorkflowVariable(XamlObject Source, string Name, string Type, string TypeKey, IReadOnlyList<XamlMember> Properties)
    : WorkflowItem(Source, Name, Type, TypeKey, Properties);

/// <summary>Where a value is in an activity.</summary>
/// <param name="name">The property, or empty for the default one. Behind it are keys, positions and inner properties, as in Handlers[1].Body.</param>
/// <param name="outer">The place that this one is a part of, such as Handlers[1].</param>
internal sealed class Place(string name, Place? outer = null)
{
    internal string Name => name;
    internal Place? Outer => outer;
}

/// <summary>
/// One activity, or another part of a workflow that Studio shows as a box: a case, a branch of an Else If, a
/// state, a transition or a step of a flowchart.
/// </summary>
internal sealed class WorkflowNode(XamlObject source, WorkflowNode? parent, Place place, bool isEntry = false)
{
    internal XamlObject Source => source;
    internal WorkflowNode? Parent => parent;
    /// <summary>
    /// The property of the parent that holds the activity, or empty for the default one. With several lists or delegates in the
    /// property it also has the key or the place, except for the first one, as in Handlers[1].
    /// </summary>
    internal string Slot => place.Name;
    internal Place Place => place;
    /// <summary>An entry of a dictionary, such as a case of a Switch. It has no place among the others.</summary>
    internal bool IsEntry => isEntry;
    internal string Type => source.Type.Text;
    internal string? IdRef => source.IdRef;
    internal int Line => source.Line;
    internal string? DisplayName { get; init; }
    internal List<XamlMember> Properties { get; } = [];
    internal List<WorkflowVariable> Variables { get; } = [];
    internal List<WorkflowNode> Children { get; } = [];
    /// <summary>The steps of a flowchart and the states of a state machine run in the order of their connections.</summary>
    internal bool IsGraph => source.Type is { IsActivityType: true, Text: "Flowchart" or "StateMachine" };
    /// <summary>A step that only connects its activity to the next one.</summary>
    internal bool IsFlowStep => source.Type is { IsActivityType: true, Text: "FlowStep" };

    /// <summary>The name for a reader. A step of a flowchart has the name of its activity.</summary>
    internal string Label => DisplayName ?? (IsFlowStep ? Children.FirstOrDefault()?.Label : null) ?? Type;
}

/// <summary>
/// The activities, arguments and variables of one XAML file. It holds everything that the file says except the
/// layout, and depends on no command and no installed package. Unknown activity types are ordinary nodes.
/// </summary>
internal sealed class WorkflowTree(XamlObject source)
{
    // Types of System.Activities. A package can have an activity with the same name.
    private static readonly HashSet<string> NotActivities = new(StringComparer.Ordinal)
    {
        "Variable", "InArgument", "OutArgument", "InOutArgument", "DelegateInArgument", "DelegateOutArgument", "ActivityAction",
        "ActivityFunc", "Literal", "VisualBasicValue", "VisualBasicReference", "CSharpValue", "CSharpReference", "AssemblyReference",
        "RequiredArgumentAttribute", "OverloadGroupAttribute"
    };
    // Types of System.Activities attach these to the workflow. A package can attach others with the same names.
    private const string Attached = "{" + XamlTypeName.Activities + "}";
    private readonly Dictionary<XamlObject, WorkflowNode> _nodes = [];
    private readonly List<XamlReference> _references = [];
    private readonly Dictionary<XamlObject, bool> _holders = [];
    // The activities and steps inside the current one. They get their nodes later, or a deep file could fill the stack.
    private readonly List<(XamlObject Source, WorkflowNode? Parent, Place Place, WorkflowNode? Graph, bool IsEntry)> _inner = [];
    private static readonly Place Default = new("");

    /// <summary>The outermost object of the file.</summary>
    internal XamlObject Source => source;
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

    /// <summary>The activity or step of an object, or null for any other object.</summary>
    internal WorkflowNode? Find(XamlObject value) => _nodes.GetValueOrDefault(value);

    internal static WorkflowTree Parse(string text)
    {
        var root = XamlObjectReader.Read(text);
        var tree = new WorkflowTree(root);
        if (root.Type is not { IsActivityType: true, Text: "Activity" }) tree.Root = tree.Build(root);
        else tree.ReadWorkflow(root, text);
        // A number such as __ReferenceID0 says nothing to a reader. A variable has a name.
        foreach (var reference in tree._references)
            if (reference.Target is { } target) reference.Label = tree.Find(target)?.Label ?? target.Label;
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
            if (member.Key == Attached + "TextExpression.NamespacesForImplementation")
                Import(member, Imports, XamlTypeName.String, item => item is XamlText { HasOwnType: false } text && text.Type?.Key == XamlTypeName.String ? text.Verbatim : null);
            else if (member.Key == Attached + "TextExpression.ReferencesForImplementation")
                Import(member, References, XamlTypeName.AssemblyReference, item => item is XamlObject { Type.Key: XamlTypeName.AssemblyReference, Members: [{ Key: XamlObject.Content, Items: [XamlText text] }] } ? text.Verbatim : null);
            // An older form. The text only says that the XML namespaces are the imports. With any other text the file does not load.
            else if (member.Key == Attached + "VisualBasic.Settings" && member.Items is [XamlText { Text: "" or "Assembly references and imported namespaces serialized as XML namespaces"
                or "Assembly references and imported namespaces for internal implementation" } settings])
            {
                if (settings.Kind != TextKind.Null) ImportNamespaces(text);
            }
            else if (owner != null && member.Key.StartsWith(owner, StringComparison.Ordinal)) defaults[member.Key[owner.Length..]] = member;
            else if (!(member.Key == "x:Class" && Class != null) && member.Key is not ("x:Members" or "Implementation")) Properties.Add(member);
        }
        var others = new XamlMember("x:Members", "x:Members");
        foreach (var item in root.Member("x:Members")?.Items ?? [])
        {
            if (item is not XamlObject { Type: { IsXaml: true, Text: "Property" } } argument)
            {
                others.Items.Add(item);
                continue;
            }
            string? label = argument.Text("Name")?.Verbatim;
            string name = label ?? "";
            var type = argument.Text("Type");
            string direction = "Property", display = type?.Text ?? "", key = type?.Canonical ?? "", inner = key;
            foreach (string kind in (string[])["In", "Out", "InOut"])
            {
                // A package can have a type with the same short name.
                string wrapper = XamlTypeName.Of(XamlTypeName.Activities, kind + "Argument").Key;
                if (key == wrapper) (direction, display) = (kind, "Object");
                else if (key.StartsWith(wrapper + "(", StringComparison.Ordinal) && key.EndsWith(')')) (direction, display, inner) = (kind, display[(kind.Length + 9)..^1], key[(wrapper.Length + 1)..^1]);
            }
            var properties = Others(argument, label == null ? null : "Name", type == null ? null : "Type");
            if (defaults.Remove(name, out var value))
            {
                var member = new XamlMember("default value", "Default"); // No member of a file has a space in its key.
                member.Items.AddRange(value.Items);
                if (inner == XamlTypeName.String)
                    foreach (var content in value.Items.OfType<XamlText>()) content.IsString = true;
                properties.Add(member);
            }
            Arguments.Add(new(argument, name, direction, display, key, properties));
        }
        Properties.AddRange(defaults.Values);
        if (others.Items.Count > 0) Properties.Add(others);

        // More than one activity is no workflow that Studio writes. Keep the rest visible instead of dropping it.
        var rest = new XamlMember("Implementation", "Implementation");
        foreach (var item in root.Member("Implementation")?.Items ?? [])
            // It can be a single expression.
            if ((item as XamlObject ?? (item as XamlText)?.Element) is { } activity && Root == null) Root = Build(activity);
            else rest.Items.Add(item);
        if (rest.Items.Count > 0) Properties.Add(rest);
    }

    /// <summary>The members of an argument or a variable except for the ones that are shown in another place.</summary>
    private static List<XamlMember> Others(XamlObject value, string? name, string? type) => value.Members.Where(member => member.Key != name && member.Key != type).ToList();

    /// <summary>Takes the names out of a list as Studio writes it. Everything else stays a property, because the file may not load with it.</summary>
    private void Import(XamlMember member, SortedSet<string> names, string type, Func<XamlValue, string?> name)
    {
        var rest = member;
        // It makes no difference which of the two lists it is.
        if (member.Items is [XamlObject { Type.Key: XamlTypeName.List or XamlTypeName.Collection } list] && list.Text(XamlObject.TypeArguments)?.Canonical == type)
        {
            // An empty list is not the same as none.
            var items = list.Member(XamlObject.Content);
            if (items == null)
            {
                var empty = new XamlMember(member.Key + " empty", "Empty list"); // No member of a file has a space in its key.
                empty.Items.Add(new XamlText(TextKind.Literal, member.Name) { Line = list.Line });
                Properties.Add(empty);
            }
            rest = new(member.Key, member.Name);
            var others = new XamlObject(list.Type) { Name = list.Name, Annotation = list.Annotation, Line = list.Line, Original = list };
            foreach (var part in list.Members)
                foreach (var item in part.Items)
                    if (part == items && name(item) is { } import) names.Add(import);
                    else if (part.Key != XamlObject.TypeArguments) others.Add(part.Key, part.Name).Items.Add(item);
            if (others.Members.Count > 0 || others.Annotation != null) rest.Items.Add(others);
        }
        if (rest.Items.Count > 0) Properties.Add(rest);
    }

    // An expression sees each namespace that the file declares together with an assembly, and the ones of a package behind an address.
    private void ImportNamespaces(string text)
    {
        using var reader = System.Xml.XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')),
            new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        while (reader.MoveToNextAttribute())
        {
            if (reader.NamespaceURI != "http://www.w3.org/2000/xmlns/" || XamlObjectReader.HasNoImports(reader.Value)) continue;
            if (!reader.Value.StartsWith("clr-namespace:", StringComparison.Ordinal)) Imports.Add(reader.Value);
            else if (reader.Value["clr-namespace:".Length..].Split(";assembly=", 2) is [var name, var assembly])
            {
                Imports.Add(name);
                References.Add(assembly);
            }
        }
    }

    private WorkflowNode Build(XamlObject root)
    {
        var open = new Stack<(XamlObject Source, WorkflowNode? Parent, Place Place, WorkflowNode? Graph, bool IsEntry)>([(root, null, Default, null, false)]);
        while (open.TryPop(out var next))
        {
            var (source, parent, place, graph, isEntry) = next;
            var node = new WorkflowNode(source, parent, place, isEntry) { DisplayName = source.Text("DisplayName")?.Verbatim };
            _nodes.TryAdd(source, node);
            Nodes.Add(node);
            parent?.Children.Add(node);
            if (node.IsGraph) graph = node;
            foreach (var member in source.Members)
            {
                if (member.Key == "DisplayName" && node.DisplayName != null) continue;
                var rest = Split(source, member, node, member.Key == XamlObjectReader.ContentMember(source.Type) ? Default : new(Slot(member)), graph);
                if (rest.Items.Count > 0) node.Properties.Add(rest);
            }
            // The first one comes next, together with everything inside it.
            for (int i = _inner.Count - 1; i >= 0; i--) open.Push(_inner[i]);
            _inner.Clear();
        }
        foreach (var node in Nodes.Where(node => node.Source.Type is { IsActivityType: true, Text: "StateMachine" }))
        {
            // It refuses a state that only a transition names, and one that the list has twice.
            var listed = (node.Source.Member("States")?.Items ?? []).Select(item => item is XamlReference state ? state.Target : item).ToLookup(item => item);
            foreach (var state in node.Children.Where(child => IsStep(child.Source)))
            {
                int times = listed[state.Source].Count();
                if (times == 1) continue;
                var member = new XamlMember("listed state", "In the list of states"); // No member of a file has a space in its key.
                member.Items.Add(new XamlText(TextKind.Literal, $"{times} times") { Line = state.Line });
                state.Properties.Add(member);
            }
        }
        return Nodes[0];
    }

    // Two packages can attach a property with the same name.
    private static string Slot(XamlMember member) => member.Key.StartsWith('{') ? member.Key : member.Name;

    /// <summary>Moves activities, steps and variables out of a member and returns the values that remain.</summary>
    private XamlMember Split(XamlObject owner, XamlMember member, WorkflowNode node, Place slot, WorkflowNode? graph)
    {
        if (member.Key == "x:Key") return member; // An object that is a key, such as an enum value.
        var rest = new XamlMember(member.Key, member.Name, member.IsDictionary);
        bool steps = node.IsGraph && member.Key is "Nodes" or "States";
        var objects = member.Items.OfType<XamlObject>().ToArray();
        // An empty branch still has its place between the others, because its condition can keep them from running.
        // Then everything in the list has a place, also an expression, a reference to an activity or an object without a name.
        bool activities = objects.Any(value => IsActivity(value, owner) || !IsWrapper(value) && HoldsActivity(value))
            || member.Key is "Activities" or "Branches" && owner.Type is { IsActivityType: true, Text: "Sequence" or "Parallel" };
        int index = 0;
        foreach (var item in member.Items)
        {
            if (item is XamlReference { Target: { } step } && steps && IsStep(step)) continue; // The step itself is written where another one leads to it.
            // A serializer writes a variable where it meets it first. This can be an expression instead of the list.
            var variable = member.Key == "Variables" ? item as XamlObject ?? (item as XamlReference)?.Target : null;
            if (variable is { Type: { IsActivityType: true, Text: "Variable" } })
            {
                var type = variable.Text(XamlObject.TypeArguments);
                string? label = variable.Text("Name")?.Verbatim;
                // No expression can use a variable that only has a label for references.
                node.Variables.Add(new(variable, label ?? "", type?.Text ?? "", type?.Canonical ?? "",
                    Others(variable, label == null ? null : "Name", type == null ? null : XamlObject.TypeArguments)));
                continue;
            }
            if (item is XamlReference reference) _references.Add(reference);
            if (item is not XamlObject value)
            {
                if (activities && !(member.IsDictionary && item.Key != null)) _inner.Add((Step(item), node, slot, graph, false));
                else rest.Items.Add(item);
                continue;
            }
            if (IsStep(value) && graph != null)
            {
                // The file nests each step into the first one that leads to it. This depends on the order of the
                // connections, so all steps belong to the flowchart here and a connection is a reference.
                _inner.Add((value, graph, Default, graph, false));
                if (steps && node == graph) continue;
                var connection = new XamlReference(value.Name ?? "") { Target = value, Key = value.Key, Line = value.Line };
                _references.Add(connection);
                rest.Items.Add(connection);
                value.Key = null;
            }
            // A branch with its own condition is a node, or an activity could change the branch without a trace.
            else if (activities) _inner.Add((value, node, slot, graph, member.IsDictionary && value.Key != null));
            else
            {
                // An ActivityAction, a list or a settings object. Its own values stay, and its activities move up. Empty ones
                // count for the place, or an activity could go from one to the other without a trace.
                var list = slot.Name.Length == 0 ? new Place(Slot(member), slot) : slot;
                var place = value.Key == null && index == 0 ? slot : new Place($"{list.Name}[{value.Key?.Index ?? $"{index}"}]", list);
                index++;
                var copy = new XamlObject(value.Type) { Key = value.Key, Name = value.Name, Annotation = value.Annotation, IsMarkup = value.IsMarkup, Line = value.Line, Original = value };
                bool same = true;
                foreach (var part in value.Members)
                {
                    var inner = part.Key == XamlObjectReader.ContentMember(value.Type) ? place : new Place(place.Name.Length == 0 ? Slot(part) : $"{place.Name}.{Slot(part)}", place);
                    var kept = Split(value, part, node, inner, graph).Items;
                    same &= kept.SequenceEqual(part.Items);
                    if (kept.Count > 0) copy.Add(part.Key, part.Name).Items.AddRange(kept);
                }
                rest.Items.Add(same ? value : copy);
            }
        }
        return rest;
    }

    /// <summary>The node for an item of a list of activities that is no object.</summary>
    private static XamlObject Step(XamlValue item)
    {
        if (item is XamlText { Element: { } element }) return element;
        var step = new XamlObject(XamlTypeName.Of(XamlTypeName.Xaml, item is XamlReference ? "Reference" : "Value")) { Key = item.Key, Line = item.Line };
        step.Add("Value", "Value").Items.Add(item);
        item.Key = null;
        return step;
    }

    /// <summary>An object that only carries activities for its owner. It has no meaning of its own.</summary>
    private static bool IsWrapper(XamlObject value) => value.Type.IsXaml || IsPart(value.Type) || IsCollection(value);

    private static bool IsPart(XamlTypeName type) => type.IsPrimitive || type.IsActivityType && NotActivities.Contains(type.Text);

    private static bool IsCollection(XamlObject value) => value.Type.Key.StartsWith("{clr-namespace:System.Collections.", StringComparison.Ordinal);

    private bool HoldsActivity(XamlObject value)
    {
        if (_holders.TryGetValue(value, out bool known)) return known;
        return _holders[value] = value.Members.SelectMany(member => member.Items).OfType<XamlObject>()
            .Any(item => IsStep(item) || IsActivity(item, value) || HoldsActivity(item));
    }

    internal static bool IsStep(XamlObject value) =>
        value.Type is { IsActivityType: true, Text: "FlowStep" or "FlowDecision" or "FlowSwitch" or "State" };

    // Studio gives each activity an ID and a display name. Files from other tools can lack both, so a standard
    // type and any object inside a standard container count without them. A list is never one.
    private static bool IsActivity(XamlObject value, XamlObject owner) => !value.IsMarkup && !IsPart(value.Type) && !IsCollection(value)
        && (value.IdRef != null || value.Member("DisplayName") != null || value.Type.IsActivityType || owner.Type.IsActivityType && !value.Type.IsXaml);
}
