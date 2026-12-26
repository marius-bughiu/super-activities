using System.Xml;
using System.Xml.Linq;
using Super.Shared;

namespace Super.Cli;

internal sealed record ActivityLocation(string File, int Line, string? IdRef, string Type);

internal sealed partial class XamlWorkflow
{
    private static readonly XNamespace Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace Statements = "clr-namespace:System.Activities.Statements;assembly=System.Activities";
    private static readonly XNamespace ActivitiesNamespace = "clr-namespace:System.Activities;assembly=System.Activities";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.uipath.com/workflow/activities";
    private static readonly XNamespace Design = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/netfx/2009/xaml/activities/presentation";
    private static readonly XNamespace Super = "clr-namespace:Super.Extensions;assembly=Super.Extensions";
    private static readonly XNamespace Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XName IdRef = Design + "WorkflowViewState.IdRef";
    private readonly XamlSource _source;
    private readonly XElement _root;
    private readonly XElement? _initial;
    private readonly XElement? _entry;
    private readonly XElement? _loader;
    private readonly Dictionary<string, XElement?> _nodes = new(StringComparer.Ordinal);
    private Dictionary<string, XElement?>? _namedActivities;

    internal IReadOnlyList<ActivityLocation> Activities { get; }
    internal bool IsInitialized { get; }
    internal ActivityLocation First { get; }

    // Analyzer reports also cover libraries, children and workflows whose
    // start-node wiring is invalid. Index their source without enforcing placement.
    internal static IEnumerable<(ActivityLocation Location, string? DisplayName, int Column, int EndColumn, string Namespace)>
        SourceLocations(string file, string text)
    {
        var root = new XamlSource(text).Root;
        foreach (var element in root.DescendantsAndSelf().Where(IsActivity))
        {
            string? display = (string?)element.Attribute("DisplayName") ??
                element.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".DisplayName", StringComparison.Ordinal)
                    && !e.HasElements)?.Value;
            int column = ((IXmlLineInfo)element).LinePosition;
            yield return (Location(file, element), display, column, column + XamlSource.QualifiedNameLength(element), element.Name.NamespaceName);
        }
    }

    private static ActivityLocation Location(string file, XElement element) => new(file,
        ((IXmlLineInfo)element).LineNumber, DesignerId(element), Placement.TypeName(TypeOf(element))!);

    internal static XamlWorkflow Parse(string file, string text)
    {
        try { return new XamlWorkflow(file, new XamlSource(text)); }
        catch (XmlException)
        {
            // XML exceptions can quote an expression, an attribute or a file path.
            throw new InvalidDataException("Invalid or unsupported XML in the workflow.");
        }
    }

    private XamlWorkflow(string file, XamlSource source)
    {
        _source = source;
        var document = source.Root;
        // The workflow schema also accepts explicit CLR names for the same
        // statements and properties. Normalize the read model only. Source
        // ranges retain the original prefixes used to write graph wiring.
        foreach (var element in document.DescendantsAndSelf())
        {
            if (element.Name.Namespace == Statements ||
                element.Name.Namespace == ActivitiesNamespace && element.Name.LocalName is "Activity" or "Activity.Implementation")
                element.Name = Wf + element.Name.LocalName;
        }
        _root = document.Name == Wf + "Activity"
            ? One(Content(Container(document, "Implementation"))) ?? throw Unsupported()
            : document;

        var activities = _root.DescendantsAndSelf().Where(IsActivity);
        // Studio can assign an ID to the Activity wrapper as well as its implementation.
        if (document != _root && DesignerId(document) != null) activities = activities.Prepend(document);
        Activities = Array.AsReadOnly(activities.Select(e => Location(file, e)).ToArray());

        XElement? start = _root;
        if (_root.Name == Wf + "Flowchart" || _root.Name == Wf + "StateMachine")
        {
            // Forward references are common. Collection order does not identify a start node.
            foreach (var node in _root.Descendants().Where(IsNode))
            {
                if (node.Attribute(X + "Name") is not { } name ||
                    node.Ancestors().First(a => a.Name == Wf + "Flowchart" || a.Name == Wf + "StateMachine") != _root)
                    continue;
                if (!_nodes.TryAdd(name.Value, node)) _nodes[name.Value] = null;
            }
            if (_root.Name == Wf + "Flowchart")
            {
                _initial = Resolve(_root, "StartNode");
                start = Placement.FlowAction<XElement, XElement>(_initial, TypeOf,
                    FlowAction, TypeOf, node => Resolve(node, "Next"));
            }
            else
            {
                _initial = Resolve(_root, "InitialState");
                start = _initial?.Name == Wf + "State" ? Action(_initial, "Entry", Entry(_initial)) : null;
            }
        }
        var (loader, first) = Placement.Initialization(start, TypeOf,
            sequence => Content(Container(sequence, "Activities")).Select(ActivityReference));
        _entry = start;
        _loader = loader;
        IsInitialized = first != null && Placement.IsSuperInitialize(TypeOf(first));
        var position = first ?? loader ?? start;
        First = Location(file, position != null && IsActivity(position) ? position : _root);
    }

    private static bool IsNode(XElement element) => element.Name.Namespace == Wf &&
        element.Name.LocalName is "FlowStep" or "FlowDecision" or "FlowSwitch" or "State";

    private static string? DesignerId(XElement element) => (string?)element.Attribute(IdRef) ??
        (element.Element(IdRef) is { HasElements: false } property ? property.Value.Trim() : null);

    // Include disabled activities in the source map. Only placement skips them.
    private static bool IsActivity(XElement element)
    {
        var name = element.Name;
        if (name.LocalName.Contains('.') || name.Namespace == X ||
            name.Namespace == Presentation || name.Namespace == Design) return false;
        // Studio can assign an IdRef to graph objects as well as activities.
        // Keep those locations without treating the objects as executable steps.
        if (DesignerId(element) != null) return true;
        if (IsNode(element)) return false;
        if ((name.Namespace == Wf || name.Namespace == ActivitiesNamespace) &&
            name.LocalName is "Variable" or "InArgument" or "OutArgument" or
            "InOutArgument" or "DelegateInArgument" or "DelegateOutArgument" or "ActivityAction" or
            "ActivityFunc" or "Catch" or "Transition" or "Literal") return false;
        // Exclude collection containers such as REFramework's argument
        // dictionary. Other CLR-mapped types can be executable actions.
        if (name.NamespaceName.StartsWith("clr-namespace:System.Collections.", StringComparison.Ordinal) &&
            Placement.TypeName(TypeOf(element)) is "System.Collections.Generic.Dictionary" or
                "System.Collections.Generic.List" or "System.Collections.ObjectModel.Collection") return false;
        return !element.Ancestors().Any(a => a.Name.Namespace == Presentation || a.Name.Namespace == Design ||
            a.Name.Namespace == X || a.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal));
    }

    private static string TypeOf(XElement element)
    {
        var name = element.Name;
        if (name == Wf + "Activity") return "System.Activities.Activity";
        if (name.Namespace == Wf) return "System.Activities.Statements." + name.LocalName;
        if (name.Namespace == Ui) return "UiPath.Core.Activities." + name.LocalName;
        const string prefix = "clr-namespace:";
        if (!name.NamespaceName.StartsWith(prefix, StringComparison.Ordinal)) return name.LocalName;
        var parts = name.NamespaceName[prefix.Length..].Split(";assembly=", 2);
        // An omitted assembly is local to the workflow, not the Super package.
        return $"{parts[0]}.{name.LocalName}, {(parts.Length == 2 ? parts[1] : "")}";
    }

    private static XElement? One(IEnumerable<XElement> elements)
    {
        using var items = elements.GetEnumerator();
        if (!items.MoveNext()) return null;
        var first = items.Current;
        return items.MoveNext() ? throw Unsupported() : first;
    }

    private static XElement? Property(XElement owner, string name) =>
        One(owner.Elements(owner.Name.Namespace + $"{owner.Name.LocalName}.{name}"));

    private static XElement Container(XElement owner, string property)
    {
        var explicitProperty = Property(owner, property);
        if (explicitProperty == null) return owner;
        if (Content(owner).Any()) throw Unsupported();
        return explicitProperty;
    }

    private static IEnumerable<XElement> Content(XElement owner) => owner.Elements().Where(e =>
        !e.Name.LocalName.Contains('.') && e.Name.Namespace != Presentation && e.Name.Namespace != Design &&
        (e.Name.Namespace != X || e.Name.LocalName is "Reference" or "Null"));

    private XElement? FlowAction(XElement node) => Action(node, "Action", One(Content(Container(node, "Action"))));

    private XElement? Action(XElement owner, string property, XElement? action)
    {
        if (owner.Attribute(property) is { } attribute)
        {
            if (action != null || Property(owner, property) != null) throw Unsupported();
            if (Markup(owner, attribute, "Null") == "") return null;
            return NamedActivity(ReferenceName(Markup(owner, attribute, "Reference")));
        }
        return action == null || action.Name == X + "Null" ? null : ActivityReference(action);
    }

    private XElement ActivityReference(XElement value) => value.Name == X + "Reference"
        ? NamedActivity(((string?)value.Attribute("Name") ?? value.Value).Trim())
        : value;

    // An action can refer to an activity declared on a different step. A
    // missing or ambiguous target must never turn that step into a no-op.
    private XElement NamedActivity(string? name)
    {
        if (string.IsNullOrEmpty(name)) throw Unsupported();
        if (_namedActivities == null)
        {
            _namedActivities = new(StringComparer.Ordinal);
            foreach (var attribute in _root.Descendants().Attributes(X + "Name"))
            {
                if (!_namedActivities.TryAdd(attribute.Value, attribute.Parent))
                    _namedActivities[attribute.Value] = null;
            }
        }
        var target = _namedActivities.GetValueOrDefault(name);
        return target != null && !IsNode(target) && IsActivity(target) ? target : throw Unsupported();
    }

    private static XElement? Entry(XElement state) =>
        Property(state, "Entry") is { } entry ? One(Content(entry)) : null;

    private XElement? Resolve(XElement owner, string property)
    {
        var container = Property(owner, property);
        string? reference;
        if (owner.Attribute(property) is { } attribute)
        {
            if (container != null) throw Unsupported();
            reference = ReferenceName(Markup(owner, attribute, "Reference"));
        }
        else
        {
            var value = container == null ? null : One(Content(container));
            if (value?.Name != X + "Reference") return value;
            reference = ((string?)value.Attribute("Name") ?? value.Value).Trim();
        }
        return reference == null ? null : _nodes.GetValueOrDefault(reference);
    }

    // x:Reference accepts a positional argument or Name = value. XML entities
    // have already been decoded, so either markup quote style is possible.
    private static string? ReferenceName(string? value)
    {
        if (value == null) return null;
        int equals = value.IndexOf('=');
        if (equals >= 0)
        {
            if (value[..equals].TrimEnd() != "Name") return null;
            value = value[(equals + 1)..].TrimStart();
        }
        if (value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0])
            value = value[1..^1];
        return value.Length > 0 && value.IndexOfAny(['\'', '"', ',', '=']) < 0 ? value : null;
    }

    private static string? Markup(XElement owner, XAttribute attribute, string kind)
    {
        string markup = attribute.Value.Trim();
        if (!markup.StartsWith('{') || !markup.EndsWith('}')) return null;
        var parts = markup[1..^1].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        int colon = parts[0].IndexOf(':');
        if (colon < 1 || parts[0][(colon + 1)..] != kind || owner.GetNamespaceOfPrefix(parts[0][..colon]) != X)
            return null;
        return parts.Length == 1 ? "" : parts[1].Trim();
    }

    private static InvalidDataException Unsupported() =>
        new("The workflow has no unambiguous supported initialization position.");
}
