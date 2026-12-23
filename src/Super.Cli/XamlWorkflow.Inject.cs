using System.Xml.Linq;
using Super.Shared;
using static Super.Cli.XamlSource;

namespace Super.Cli;

internal sealed partial class XamlWorkflow
{
    internal string Inject()
    {
        if (IsInitialized) return _source.Text;
        // The first successful binding seals the registry. Inserting a default
        // initializer ahead of a configured one could silently change the run.
        if (_root.DescendantsAndSelf().Any(ConfiguredInitializer))
            throw new InvalidDataException("A later Super Initialize has settings. Move it manually to the start, " +
                "after any leading Load Configuration.");

        // Never prepend an initializer when doing so could bind the defaults
        // before a loader runs. Edit only the Sequence that established placement.
        var loaders = _root.DescendantsAndSelf().Where(e => e.Name.LocalName == "LoadConfiguration" &&
            Placement.IsLoadConfiguration(TypeOf(e)) && !InComment(e)).Take(2).ToArray();
        if (loaders.Length != 0 || _loader != null)
        {
            if (loaders.Length != 1 || loaders[0] != _loader || _loader?.Parent is not { } parent ||
                _entry == null || _entry.Name != Wf + "Sequence" || Container(_entry, "Activities") != parent ||
                Referenced(_entry) || Referenced(_loader))
                throw new InvalidDataException("Place one Load Configuration first and Super Initialize immediately " +
                    "after it in the same entry Sequence. Review the workflow manually.");
            return _source.Apply(_source.Insert(parent, Initializer(parent), _loader.ElementsAfterSelf().FirstOrDefault()));
        }
        if (_root.Name == Wf + "Sequence") return InjectSequence(_root);
        if (_root.Name == Wf + "Flowchart") return InjectFlowchart();
        if (_root.Name == Wf + "StateMachine") return InjectState();
        throw Unsupported();
    }

    // A named activity can be shared by multiple actions. Do not edit its
    // declaration when one of those actions happens to be the entry point.
    private bool Referenced(XElement activity)
    {
        if (activity.Attribute(X + "Name") is not { } name) return false;
        return _root.Descendants(X + "Reference").Any(e =>
                   ((string?)e.Attribute("Name") ?? e.Value).Trim() == name.Value && !InComment(e)) ||
            _root.DescendantsAndSelf().Attributes().Any(a =>
                ReferenceName(Markup(a.Parent!, a, "Reference")) == name.Value && !InComment(a.Parent!));
    }

    private static bool InComment(XElement element) =>
        element.AncestorsAndSelf().Any(a => Placement.IsDisabled(TypeOf(a)));

    private static bool ConfiguredInitializer(XElement activity)
    {
        if (!Placement.IsSuperInitialize(TypeOf(activity)) || InComment(activity)) return false;
        static bool Metadata(XName name) =>
            name.Namespace == Presentation || name.Namespace == Design || name.Namespace == Compatibility;
        return activity.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != "DisplayName" &&
            a.Name != X + "Name" && !Metadata(a.Name)) || activity.Elements().Any(e => !Metadata(e.Name));
    }

    private string InjectSequence(XElement sequence)
    {
        var parent = Container(sequence, "Activities");
        var first = Content(parent).FirstOrDefault();
        return _source.Apply(_source.Insert(parent, Initializer(parent), first));
    }

    private string InjectState()
    {
        if (_initial?.Name != Wf + "State") throw Unsupported();
        var attribute = _initial.Attribute("Entry");
        if (attribute != null && Markup(_initial, attribute, "Null") != "") throw Unsupported();
        if (Property(_initial, "Entry") is not { } entry)
        {
            string property = Qualified(_initial, "State.Entry");
            string add = $"<{property}>{Initializer(_initial)}</{property}>";
            var edit = _source.Insert(_initial, add, Property(_initial, "Transitions"));
            return attribute == null ? _source.Apply(edit) : _source.Apply(edit, _source.Remove(attribute));
        }

        if (attribute != null) throw Unsupported();
        var old = Entry(_initial);
        if (old?.Name == Wf + "Sequence") return InjectSequence(old);
        if (old == null) return _source.Apply(_source.Insert(entry, Initializer(entry)));
        if (old.Name == X + "Null") return _source.Apply(_source.Replace(old, Initializer(entry)));
        if (old.Name.Namespace == X) throw Unsupported();
        string sequence = Qualified(entry, "Sequence");
        return _source.Apply(_source.Wrap(old, $"<{sequence}>{Initializer(entry)}", $"</{sequence}>"));
    }

    private string InjectFlowchart()
    {
        if (_initial == null || !IsNode(_initial) || _initial.Name == Wf + "State") throw Unsupported();
        var start = Property(_root, "StartNode");
        var scope = start ?? _root;
        var members = Container(_root, "Nodes");
        string id = Fresh("superInitialize", X + "Name");
        string step = Qualified(scope, "FlowStep");
        string x = Prefix(scope, X, "x", out string declaration);
        string open = $"<{step}{declaration} {x}:Name=\"{id}\">{Initializer(scope)}<{step}.Next>";
        string close = $"</{step}.Next></{step}>";
        var last = Content(members).LastOrDefault();
        var reference = _source.Insert(members, Reference(members, id), last?.ElementsAfterSelf().FirstOrDefault());

        // Keep the original start object (or its forward reference) intact.
        // Existing back edges must continue to point to it, not to the new step.
        if (start != null)
            return _source.Apply(_source.Wrap(One(Content(start))!, open, close), reference);

        // Move an attribute-form reference into the new StartNode property.
        var attribute = _root.Attribute("StartNode")!;
        string previous = Reference(scope, _initial.Attribute(X + "Name")!.Value);
        string property = Qualified(scope, "Flowchart.StartNode");
        var node = _source.Insert(_root, $"<{property}>{open}{previous}{close}</{property}>",
            members == _root ? Content(_root).FirstOrDefault() : members);
        return _source.Apply(_source.Remove(attribute), node, reference);
    }

    private static string Reference(XElement scope, string name)
    {
        string x = Prefix(scope, X, "x", out string declaration);
        return $"<{x}:Reference{declaration}>{new XText(name)}</{x}:Reference>";
    }

    private string Initializer(XElement scope)
    {
        string super = Prefix(scope, Super, "super", out string library);
        string design = Prefix(scope, Design, "sap2010", out string view);
        string mc = Prefix(scope, Compatibility, "mc", out string compatibility);
        string id = Fresh("SuperInitialize_", IdRef);
        return $"<{super}:SuperInitialize{library}{view}{compatibility} {mc}:Ignorable=\"{design}\" " +
            $"{design}:WorkflowViewState.IdRef=\"{id}\" />";
    }

    private string Fresh(string basis, XName key)
    {
        var used = _source.Root.DescendantsAndSelf().Attributes()
            .Where(a => a.Name == key || a.Name == "Id" || a.Name == "Name")
            .Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
        if (key == IdRef)
            used.UnionWith(_source.Root.Descendants(IdRef).Where(p => !p.HasElements).Select(p => p.Value.Trim()));
        int index = 1;
        while (used.Contains(basis + index)) index++;
        return basis + index;
    }

    // Declare missing aliases locally so an insertion never changes how the
    // existing workflow's expressions or markup extensions resolve their names.
    private static string Prefix(XElement scope, XNamespace ns, string preferred, out string declaration)
    {
        declaration = "";
        if (scope.GetPrefixOfNamespace(ns) is { Length: > 0 } existing) return existing;
        string prefix = preferred;
        for (int i = 1; scope.GetNamespaceOfPrefix(prefix) != null; i++) prefix = preferred + i;
        declaration = $" xmlns:{prefix}=\"{ns}\"";
        return prefix;
    }
}
