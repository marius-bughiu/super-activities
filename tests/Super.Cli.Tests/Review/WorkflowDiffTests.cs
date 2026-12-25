using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using Super.Cli.Review;
using Super.Cli.Xaml;
using Xunit;

namespace Super.Cli.Tests.Review;

public sealed class WorkflowDiffTests
{
    private const string Header = """<Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:ui="http://schemas.uipath.com/workflow/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:s="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation">""";

    public static TheoryData<string, string> Rewrites()
    {
        var data = new TheoryData<string, string>();
        foreach (string file in new[] { "Data/Review/Framework.xaml", "Data/Review/Flowchart.xaml", "Data/Review/ElseIf.xaml", "Data/Review/References.xaml", "Data/Review/Markup.xaml", "workflow-review/after/Main.xaml" })
            foreach (string rewrite in XamlRewriter.Names) data.Add(file, rewrite);
        return data;
    }

    [Theory]
    [MemberData(nameof(Rewrites))]
    public void ARewriteIsNoChange(string file, string rewrite)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
        for (int seed = 0; seed < 5; seed++)
        {
            string other = new XamlRewriter(new Random(seed)).Rewrite(text, rewrite);
            AssertSame(text, other, $"{rewrite} {seed}");
            AssertSame(other, text, $"{rewrite} {seed}");
        }
    }

    [Fact]
    public void RandomRewritesOfEveryWorkflowInThisRepositoryAreNoChange()
    {
        string[] files = Corpus();
        Assert.True(files.Length > 60, $"Only {files.Length} files.");
        files = [.. files, Fixture("ElseIf.xaml"), Fixture("References.xaml"), Fixture("Markup.xaml")];
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            for (int seed = 0; seed < 8; seed++)
            {
                var random = new Random(seed);
                string[] names = [.. XamlRewriter.Names];
                random.Shuffle(names);
                string other = new XamlRewriter(random).Rewrite(text, names[..random.Next(2, names.Length)]);
                AssertSame(text, other, $"{file} {seed}");
                // A renamed file is found by its content.
                Assert.True(NodeMatch.Fingerprint(WorkflowTree.Parse(text)) == NodeMatch.Fingerprint(WorkflowTree.Parse(other)), $"{file} {seed} has another fingerprint.");
            }
        }
    }

    // The other direction: whatever a run can notice must appear, also a file that no longer loads after a merge.
    [Fact]
    public async Task EveryChangeThatARunCanNoticeIsReported()
    {
        string[] small = [Fixture("References.xaml"), Fixture("Markup.xaml")], fixtures = [Fixture("Framework.xaml"), Fixture("Flowchart.xaml"), Fixture("ElseIf.xaml"), .. small];
        var files = Corpus().Concat(fixtures);
        var hidden = new ConcurrentBag<string>();
        int compared = 0;
        await System.Threading.Tasks.Parallel.ForEachAsync(from file in files from ids in new[] { true, false } select (File: file, Ids: ids), (item, _) =>
        {
            string text = File.ReadAllText(item.File);
            // Files that no Studio wrote have no IDs.
            if (!item.Ids) text = System.Text.RegularExpressions.Regex.Replace(text, "sap2010:WorkflowViewState.IdRef=\"[^\"]+\"", "");
            var tree = WorkflowTree.Parse(text);
            // All of them take minutes. The seed keeps the choice the same.
            var random = new Random(7);
            int count = Mutations(XDocument.Parse(text)).Count();
            foreach (int i in Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(small.Contains(item.File) ? count : 200))
            {
                var copy = XDocument.Parse(text);
                var (name, change) = Mutations(copy).ElementAt(i);
                change();
                var other = WorkflowTree.Parse(copy.ToString(SaveOptions.DisableFormatting));
                if (WorkflowDiff.Compare(tree, other).Count == 0 || WorkflowDiff.Compare(other, tree).Count == 0) hidden.Add($"{Path.GetFileName(item.File)} {(item.Ids ? "" : "without IDs")}: {name}");
                // Also if shared objects now have their definitions elsewhere, and the activities each other's IDs.
                other = WorkflowTree.Parse(new XamlRewriter(new Random(i)).Rewrite(copy.ToString(SaveOptions.DisableFormatting), "Definitions", "References", "Ids"));
                if (WorkflowDiff.Compare(tree, other).Count == 0 || WorkflowDiff.Compare(other, tree).Count == 0) hidden.Add($"{Path.GetFileName(item.File)} {(item.Ids ? "" : "without IDs")}: {name}, rewritten");
                Interlocked.Increment(ref compared);
            }
            return ValueTask.CompletedTask;
        });
        Assert.True(hidden.IsEmpty, string.Join('\n', hidden.Order().Take(20)));
        Assert.InRange(compared, 5000, int.MaxValue);
    }

    private static IEnumerable<(string Name, Action Change)> Mutations(XDocument document)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] layout = ["ViewState", "HintSize", "ViewStateManager", "Symbol", "IdRef"];
        var all = document.Root!.DescendantsAndSelf().Where(element => !element.AncestorsAndSelf().Any(ancestor => layout.Any(name => ancestor.Name.LocalName.EndsWith("." + name, StringComparison.Ordinal)))).ToArray();
        var random = new Random(all.Length);
        XNamespace contoso = "clr-namespace:Contoso;assembly=Contoso";
        foreach (var change in References(all, x).Concat(Prefixes(document.Root!, all)).Concat(Designer(document.Root!))) yield return change;
        foreach (var element in all)
        {
            string name = string.Join('/', element.AncestorsAndSelf().Take(3).Reverse().Select(item => item.Name.LocalName));
            // A package can attach a property with a name that this tool knows from another owner.
            string foreign = Foreign[random.Next(Foreign.Length)];
            yield return ($"{name} with {foreign}", () => element.SetAttributeValue(contoso + foreign, "1"));
            yield return (name + " with x:Uid", () => element.SetAttributeValue(x + "Uid", "1"));
            if (element.Attribute("Name") is { } named && element.Name.LocalName is "Variable" or "Property" or "DelegateInArgument")
                yield return (name + " with a label for a name", () => { named.Remove(); element.SetAttributeValue(x + "Name", element.Name.LocalName == "Property" ? null : named.Value); });
            if (element.Attribute(x + "TypeArguments") == null) yield return (name + " with type arguments", () => element.SetAttributeValue(x + "TypeArguments", "x:String"));
            foreach (var attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.LocalName is "Ignorable" or "Capacity" or "space" || attribute.Name == x + "Name"
                    || layout.Any(layout => attribute.Name.LocalName.EndsWith("." + layout, StringComparison.Ordinal))) continue;
                string label = $"{name}.{attribute.Name.LocalName}", value = attribute.Value;
                yield return (label, () => attribute.Value = value.EndsWith(']') ? value[..^1] + " + 1]" : value.EndsWith(')') ? value[..^1] + "X)" : value + "X");
                if (attribute.Name != x + "Class") yield return (label + " removed", attribute.Remove);
                if (value.Contains("InArgument(")) yield return (label + " as output", () => attribute.Value = value.Replace("InArgument(", "OutArgument("));
                if (value.StartsWith("{x:Type ", StringComparison.Ordinal)) yield return (label + " as member", () => attribute.Value = value.Replace("Type", "Static"));
                if (value.StartsWith("{x:", StringComparison.Ordinal))
                {
                    yield return (label + " with another argument", () => attribute.Value = value[..^1] + " X}");
                    if (value.Contains(' ')) yield return (label + " with an unknown argument", () => attribute.Value = value.Insert(value.IndexOf(' ') + 1, "X="));
                }
                if (value.StartsWith('{') && !value.StartsWith("{}", StringComparison.Ordinal) && !value.Contains("Reference"))
                    foreach (System.Text.RegularExpressions.Match word in System.Text.RegularExpressions.Regex.Matches(value, @"\w+"))
                    {
                        yield return ($"{label} with {word}X", () => attribute.Value = value.Insert(word.Index + word.Length, "X"));
                        yield return ($"{label} with a brace at {word}", () => attribute.Value = value.Insert(word.Index + word.Length, "{"));
                    }
                if (attribute.Name == x + "Key" && value is "" or "{x:Null}") yield return (label + " null", () => attribute.Value = value.Length == 0 ? "{x:Null}" : "");
                yield return (label + " as text", () => attribute.Value = "{}" + (value.StartsWith('{') ? value : $"{{{value}}}"));
                if (attribute.Name.Namespace == XNamespace.None) yield return (label + " also as an element", () => element.AddFirst(new XElement(element.Name.Namespace + $"{element.Name.LocalName}.{attribute.Name.LocalName}", value)));
                // A type name and markup have no white space of their own.
                if (attribute.Name.LocalName is not ("TypeArguments" or "Type") && !value.StartsWith('{')) yield return (label + " with a space", () => attribute.Value = value + " ");
            }
            if (element == document.Root || element.Parent is not { } parent) continue;

            bool property = element.Name.LocalName.Contains('.') || element.Name == x + "Members" || element.Name == x + "Key";
            // The order of steps, arguments, variables and imports has no effect. The list of a flowchart only repeats its steps.
            bool free = parent.Name.LocalName is "Flowchart" or "StateMachine" or "Members" || parent.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal)
                || parent.Parent?.Name.LocalName.StartsWith("TextExpression.", StringComparison.Ordinal) == true;
            bool step = element.Name == x + "Reference" && parent.Name.LocalName is "Flowchart";
            if (!step) yield return (name + " removed", element.Remove);
            yield return (name + " renamed", () => element.Name = element.Name.Namespace + (element.Name.LocalName + "X"));
            if (!element.HasElements && element.Value.Length > 0 && !step) yield return (name + " text", () => element.Value += "X");
            yield return (name + " of another library", () => element.Name = contoso + element.Name.LocalName);
            if (property)
            {
                yield return (name + " twice", () => element.AddAfterSelf(new XElement(element)));
                yield return (name + " again without a value", () => element.AddAfterSelf(new XElement(element.Name)));
                // The content then stands before and behind it.
                if (parent.Elements().Where(other => !other.Name.LocalName.Contains('.') && other.Name != x + "Members" && other.Name != x + "Key").Skip(1).FirstOrDefault() is { } second)
                    yield return (name + " between the content", () => { element.Remove(); second.AddBeforeSelf(element); });
                continue;
            }
            if (Twins.FirstOrDefault(twin => twin.One == element.Name.LocalName).Other is { } twin) yield return ($"{name} as {twin}", () => element.Name = element.Name.Namespace + twin);
            if (element.Name.Namespace == x && element.Name.LocalName is not ("String" or "Reference" or "Null" or "Property") && !element.HasElements)
            {
                // The same characters without the type. A key stays an element.
                if (parent.Name == x + "Key") yield return (name + " as text", () => parent.Value = element.Value);
                else if (parent.Name.LocalName.Contains('.') && parent.Elements().Count() == 1)
                    yield return (name + " as attribute", () => { parent.Parent!.SetAttributeValue(parent.Name.LocalName[(parent.Name.LocalName.IndexOf('.') + 1)..], element.Value); parent.Remove(); });
            }
            if (!free) yield return (name + " twice", () => element.AddAfterSelf(new XElement(element)));

            var next = element.ElementsAfterSelf().FirstOrDefault(other => !other.Name.LocalName.Contains('.'));
            if (next != null && element.Attribute(x + "Key") is { } key && next.Attribute(x + "Key") is { } other) yield return (name + " key", () => (key.Value, other.Value) = (other.Value, key.Value));
            // An entry of a dictionary has no place.
            else if (next != null && !free && element.Attribute(x + "Key") == null && element.Element(x + "Key") == null && !XNode.DeepEquals(element, next)) yield return (name + " order", () => { element.Remove(); next.AddAfterSelf(element); });
            if (free || element.Name.LocalName is "InArgument") continue;
            // Into another container, also into another branch of the same activity, or next to a delegate instead of inside.
            foreach (var target in all.Where(target => target != parent && target.HasElements && !target.AncestorsAndSelf().Contains(element) && !target.AncestorsAndSelf().Any(ancestor =>
                ancestor.Name == x + "Members" || ancestor.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal) || ancestor.Name.LocalName.StartsWith("TextExpression.", StringComparison.Ordinal))).OrderBy(_ => random.Next()).Take(4))
                yield return ($"{name} to {target.Parent?.Name.LocalName}/{target.Name.LocalName}", () => { element.Remove(); target.Add(element); });
        }
    }

    // Names of members that the comparison leaves out or treats in another way if they have the right owner.
    private static readonly string[] Foreign =
    [
        "VirtualizedContainerService.HintSize", "WorkflowViewStateService.ViewState", "WorkflowViewState.IdRef", "WorkflowViewState.ViewStateManager", "Annotation.AnnotationText",
        "DebugSymbol.Symbol", "List.Capacity", "Target.ContentHash", "TextExpression.NamespacesForImplementation", "TextExpression.ReferencesForImplementation", "VisualBasic.Settings",
        "Activity.DisplayName", "Sequence.Variables", "Order.Id", "Ignorable", "Capacity", "IconBase64", "DisplayName", "Name", "Key", "TypeArguments", "Class"
    ];

    // Elements that hold the same text and mean something else.
    private static readonly (string One, string Other)[] Twins =
    [
        ("CSharpValue", "CSharpReference"), ("CSharpReference", "CSharpValue"), ("VisualBasicValue", "VisualBasicReference"), ("VisualBasicReference", "VisualBasicValue"),
        ("InArgument", "OutArgument"), ("OutArgument", "InArgument"), ("InOutArgument", "OutArgument"), ("VariableValue", "VariableReference"), ("VariableReference", "VariableValue"),
        ("CSharpValue", "VisualBasicValue"), ("Int32", "Int64"), ("Boolean", "String"), ("String", "Int32"), ("AssemblyReference", "Literal")
    ];

    // Another object behind the same label, or another label. The list of a flowchart only repeats its steps.
    private static IEnumerable<(string Name, Action Change)> References(XElement[] all, XNamespace x)
    {
        var labels = all.Select(element => element.Attribute(x + "Name")).OfType<XAttribute>().ToArray();
        var used = new List<(string Name, bool Free, Action<string> Set)>();
        foreach (var element in all.Where(element => element.Name == x + "Reference" && element.Parent!.Name.LocalName is not ("Flowchart" or "StateMachine")))
            used.Add((element.Nodes().OfType<XText>().First().Value, element.Parent!.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal), name => element.Nodes().OfType<XText>().First().Value = name));
        foreach (var attribute in all.Attributes().Where(attribute => attribute.Value.StartsWith("{x:Reference ", StringComparison.Ordinal)))
            used.Add((attribute.Value[13..^1], false, name => attribute.Value = $"{{x:Reference {name}}}"));
        foreach (var (name, _, set) in used)
            foreach (var label in labels.Where(label => label.Value != name)) yield return ($"{name} leads to {label.Value}", () => set(label.Value));
        // It can only hold steps. And a name can belong to one object only.
        foreach (var step in all.Where(element => element.Name == x + "Reference" && element.Parent!.Name.LocalName is "Flowchart" or "StateMachine"))
            foreach (var label in labels.Where(label => label.Parent!.Name.LocalName is not ("FlowStep" or "FlowDecision" or "FlowSwitch" or "State")))
                yield return ($"a step leads to {label.Value}", () => step.Nodes().OfType<XText>().First().Value = label.Value);
        foreach (var label in labels.Skip(1)) yield return ($"{label.Value} named {labels[0].Value}", () => label.Value = labels[0].Value);
        foreach (var label in labels) yield return ($"{label.Value} without a name", () => label.Value += "-");
        foreach (var element in all.Where(element => element.Name == x + "Reference")) yield return ($"{element.Value} with a label", () => element.SetAttributeValue(x + "Name", "label"));
        // Two variables of one list that trade their places are no change.
        foreach (var (first, second) in from first in labels from second in labels where string.CompareOrdinal(first.Value, second.Value) < 0 select (first, second))
            if (used.Any(use => !use.Free && (use.Name == first.Value || use.Name == second.Value))) yield return ($"{first.Value} and {second.Value} traded", () => (first.Value, second.Value) = (second.Value, first.Value));
    }

    // A robot has no designer. It only skips the data of a designer that this list names.
    private static IEnumerable<(string Name, Action Change)> Designer(XElement root)
    {
        if (root.Attribute(XNamespace.Get("http://schemas.openxmlformats.org/markup-compatibility/2006") + "Ignorable") is not { } list) yield break;
        string[] prefixes = list.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string prefix in prefixes)
            if (root.GetNamespaceOfPrefix(prefix) is { } ns && ns.NamespaceName.EndsWith("/presentation", StringComparison.Ordinal)
                && root.DescendantsAndSelf().Any(element => element.Name.Namespace == ns || element.Attributes().Any(attribute => attribute.Name.Namespace == ns)))
                yield return ($"{prefix} not ignorable", () => list.Value = string.Join(' ', prefixes.Except([prefix])));
        yield return ("another namespace ignorable", () => { root.SetAttributeValue(XNamespace.Xmlns + "contoso", "http://contoso"); list.Value += " contoso"; });
    }

    // Element names keep their namespace here, so only the types in texts change.
    private static IEnumerable<(string Name, Action Change)> Prefixes(XElement root, XElement[] all)
    {
        foreach (var declaration in root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.Xmlns))
        {
            string prefix = declaration.Name.LocalName;
            if (all.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && System.Text.RegularExpressions.Regex.IsMatch(attribute.Value, $@"^([\w:]+\()?{prefix}:\w[\w:(), ]*$")))
                yield return ($"{prefix} for another library", () => declaration.Value = "clr-namespace:Contoso;assembly=Contoso");
        }
    }

    [Fact]
    public void LineEndingsAndEncodingsAreNoChange()
    {
        string text = File.ReadAllText(Fixture("Framework.xaml")).ReplaceLineEndings("\n");
        var tree = WorkflowTree.Parse(text);
        foreach (string other in new[] { text.Replace("\n", "\r\n"), text.Replace("\n", "\r"), "\uFEFF" + text })
            Assert.Empty(WorkflowDiff.Compare(tree, WorkflowTree.Parse(other)));
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
            Assert.Empty(WorkflowDiff.Compare(tree, WorkflowTree.Parse(SourceFile.Decode("Main.xaml", [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]).Text)));
    }

    [Fact]
    public void OneExpressionIsOneChangeWithItsPlace()
    {
        string text = File.ReadAllText(Fixture("Framework.xaml"));
        var change = Assert.Single(Diff(text, text.Replace("[in_QueueName]</InArgument>", "[in_QueueName.Trim]</InArgument>")));
        Assert.Equal((ChangeKind.Changed, ItemKind.Activity, "Use the queue of the caller", "Assign"), (change.Kind, change.Item, change.Name, change.Type));
        Assert.StartsWith("Assign_", change.IdRef);
        Assert.Contains("Use the queue of the caller", text.Split('\n')[change.Line!.Value - 1]);
        var property = Assert.Single(change.Properties);
        Assert.Equal(("Value", "[in_QueueName]", "[in_QueueName.Trim]"), (property.Name, Source(property.Before), Source(property.After)));
        Assert.Equal(["...", "Initialize the process", "First run (Then)", "Load the configuration", "Queue name from the caller (Then)"], change.Container);
    }

    [Fact]
    public void ArgumentsAndVariablesKeepTheirIdentityWhenOneThingChanges()
    {
        static string With(string arguments, string variables) =>
            $"{Header}<x:Members>{arguments}</x:Members><Sequence><Sequence.Variables>{variables}</Sequence.Variables></Sequence></Activity>";
        static string Argument(string name, string type = "InArgument(x:String)") => $"""<x:Property Name="{name}" Type="{type}" />""";
        static string Variable(string name, string rest = "") => $"""<Variable x:TypeArguments="x:Int32" Name="{name}" {rest}/>""";
        string before = With(Argument("in_A") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a") + Variable("b"));

        var renamed = Assert.Single(Diff(before, With(Argument("in_X") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a") + Variable("b"))));
        Assert.Equal((ChangeKind.Renamed, ItemKind.Argument, "in_A", "in_X", "In String"), (renamed.Kind, renamed.Item, renamed.OldName, renamed.Name, renamed.Type));

        // The new argument at the end has the same signature. The place tells which one is the renamed one.
        var both = Diff(before, With(Argument("in_X") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)") + Argument("in_New"), Variable("a") + Variable("b")));
        Assert.Equal([(ChangeKind.Renamed, "in_X"), (ChangeKind.Added, "in_New")], both.Select(change => (change.Kind, change.Name)));

        var typed = Assert.Single(Diff(before, With(Argument("in_A", "InArgument(x:Int32)") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a") + Variable("b"))));
        Assert.Equal(("Type", "In String", "In Int32"), (typed.Properties[0].Name, Source(typed.Properties[0].Before), Source(typed.Properties[0].After)));

        var direction = Assert.Single(Diff(before, With(Argument("in_A", "InOutArgument(x:String)") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a") + Variable("b"))));
        Assert.Equal("InOut String", direction.Type);

        var variables = Diff(before, With(Argument("in_A") + Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a", "Default=\"5\" ") + Variable("c") + Variable("d")));
        Assert.Equal([(ChangeKind.Changed, "a"), (ChangeKind.Renamed, "c"), (ChangeKind.Added, "d")], variables.Select(change => (change.Kind, change.Name)));
        Assert.Equal("5", Source(variables[0].Properties[0].After));

        var removed = Assert.Single(Diff(before, With(Argument("in_B") + Argument("out_C", "OutArgument(x:String)"), Variable("a") + Variable("b"))));
        Assert.Equal((ChangeKind.Removed, "in_A"), (removed.Kind, removed.Name));
    }

    [Fact]
    public void TheDefaultValueOfAnArgumentIsPartOfIt()
    {
        static string With(string value) => Header.Replace("x:Class", $"xmlns:this=\"clr-namespace:\" this:Main.in_Limit=\"{value}\" x:Class")
            + """<x:Members><x:Property Name="in_Limit" Type="InArgument(x:Int32)" /></x:Members><Sequence /></Activity>""";
        var change = Assert.Single(Diff(With("5"), With("6")));
        Assert.Equal((ItemKind.Argument, "in_Limit", "Default", "5", "6"), (change.Item, change.Name, change.Properties[0].Name, Source(change.Properties[0].Before), Source(change.Properties[0].After)));
        // The same default in element syntax.
        string element = Header.Replace("x:Class", "xmlns:this=\"clr-namespace:\" x:Class")
            + """<x:Members><x:Property Name="in_Limit" Type="InArgument(x:Int32)" /></x:Members><this:Main.in_Limit><InArgument x:TypeArguments="x:Int32">5</InArgument></this:Main.in_Limit><Sequence /></Activity>""";
        Assert.Empty(Diff(With("5"), element));
    }

    // A package can use the name of a part of System.Activities for an activity of its own.
    [Theory]
    [InlineData("Literal")]
    [InlineData("Variable")]
    [InlineData("InArgument")]
    [InlineData("ActivityAction")]
    [InlineData("CSharpValue")]
    [InlineData("FlowStep")]
    public void AnActivityWithTheNameOfAPartIsAnActivity(string name)
    {
        string custom = $"""<c:{name} xmlns:c="clr-namespace:Custom;assembly=Custom" DisplayName="Check" s:WorkflowViewState.IdRef="{name}_1" Level="1" />""", log = Log("Log", "LogMessage_1");
        var moved = Assert.Single(Diff(Workflow(custom, log), Workflow(log, custom)));
        Assert.Equal((ChangeKind.Moved, ItemKind.Activity), (moved.Kind, moved.Item));
        var changed = Assert.Single(Diff(Workflow(custom, log), Workflow(custom.Replace("Level=\"1\"", "Level=\"2\""), log)));
        Assert.Equal((ChangeKind.Changed, "Check", name, "Level"), (changed.Kind, changed.Name, changed.Type, Assert.Single(changed.Properties).Name));
        Assert.Equal((ChangeKind.Removed, "Check"), Diff(Workflow(custom, log), Workflow(log)).Select(change => (change.Kind, change.Name)).Single());

        // It can also hold activities. A report names it as their container.
        string scope = custom.Replace(" />", $">{log}</c:{name}>");
        var inner = Assert.Single(Diff(Workflow(scope), Workflow(scope.Replace("Message=\"m\"", "Message=\"n\""))));
        Assert.Equal(("Log", "Sequence_1, Check"), (inner.Name, string.Join(", ", inner.Container)));
        Assert.Contains($"{name} \"Check\" @", new Digest([], [new("Main.xaml", WorkflowTree.Parse(Workflow(scope)), null)]).Write(4000));
    }

    // System.Activities attaches the lists of imports and references to a workflow. A package can attach properties with the same names.
    [Theory]
    [InlineData("TextExpression.NamespacesForImplementation", """<l:List x:TypeArguments="x:String"><x:String>Linq</x:String></l:List>""")]
    [InlineData("TextExpression.ReferencesForImplementation", """<l:List x:TypeArguments="AssemblyReference"><AssemblyReference>Linq</AssemblyReference></l:List>""")]
    [InlineData("VisualBasic.Settings", Settings)]
    public void AnAttachedPropertyOfAPackageHoldsNoImports(string name, string value)
    {
        string With(string prefix, string text) => Header.Replace("x:Class", """xmlns:l="clr-namespace:System.Collections.Generic;assembly=mscorlib" xmlns:c="clr-namespace:Custom;assembly=Custom" x:Class""")
            + $"<{prefix}{name}>{text}</{prefix}{name}><Sequence /></Activity>";
        foreach (var (before, after) in new[] { ("", "c:"), ("c:", "") })
        {
            var changes = Diff(With(before, value), With(after, value));
            Assert.All(Assert.Single(changes, change => change.Item == ItemKind.Workflow).Properties, property => Assert.StartsWith(name, property.Name));
            Assert.Contains(changes, change => change.Item is ItemKind.Import or ItemKind.Reference);
        }
        // A change of its value is one of the workflow too.
        var own = Assert.Single(Diff(With("c:", value), With("c:", value.Replace("Linq", "Text").Replace("imported", "all"))));
        Assert.Equal(ItemKind.Workflow, own.Item);
        Assert.StartsWith(name, Assert.Single(own.Properties).Name);
    }

    private const string Settings = "Assembly references and imported namespaces serialized as XML namespaces";

    // Older files have no lists. An expression then sees every namespace that the file declares together with its assembly.
    [Fact]
    public void TheNamespacesOfAnOlderFileAreItsImports()
    {
        static string With(string declaration, string settings = Settings) => Header.Replace("x:Class",
            $"xmlns:v=\"clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities\" {declaration} v:VisualBasic.Settings=\"{settings}\" x:Class") + "<Sequence /></Activity>";
        static string[] Changes(string before, string after) =>
            [.. Diff(before, after).Select(change => $"{change.Kind} {change.Item} {change.Name}{string.Concat(change.Properties.Select(property => $", {property.Name}: {Source(property.Before)} -> {Source(property.After)}"))}").Order(StringComparer.Ordinal)];
        const string data = """xmlns:d="clr-namespace:System.Data;assembly=System.Data" """, custom = """xmlns:d="http://schemas.contoso.com/orders" """;
        Assert.Equal(["Added Import System.Data", "Added Reference System.Data"], Changes(With(""), With(data)));
        Assert.Equal(["Added Reference System.Data.Common", "Removed Reference System.Data"], Changes(With(data), With(data.Replace("assembly=System.Data", "assembly=System.Data.Common"))));
        // The assemblies of a package say which namespaces belong to its address.
        Assert.Equal(["Removed Import http://schemas.contoso.com/orders"], Changes(With(custom), With("")));
        Assert.Empty(Changes(With(data), With(data.Replace("xmlns:d", "xmlns:e"))));
        // A file that loads can only have three texts.
        Assert.Empty(Changes(With(data), With(data, Settings.Replace("serialized as XML namespaces", "for internal implementation"))));
        Assert.Equal(["Changed Workflow Main, VisualBasic.Settings: Assembly references -> Assembly reference"], Changes(With(data, "Assembly references"), With(data, "Assembly reference")));
    }

    // Studio writes one of two types of lists. An empty list is still a list, and not the same as none.
    [Theory]
    [InlineData("NamespacesForImplementation", "x:String", "<x:String>System</x:String>")]
    [InlineData("ReferencesForImplementation", "AssemblyReference", "<AssemblyReference>System</AssemblyReference>")]
    public void AnEmptyListOfImportsIsNotTheSameAsNone(string name, string type, string entry)
    {
        string With(string list, string content, string types) => Header.Replace("x:Class", """xmlns:l="clr-namespace:System.Collections.Generic;assembly=mscorlib" xmlns:c="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib" x:Class""")
            + $"<TextExpression.{name}><{list} x:TypeArguments=\"{types}\">{content}</{list}></TextExpression.{name}><Sequence /></Activity>";
        string empty = With("l:List", "", type), none = Header + "<Sequence /></Activity>";
        Assert.Empty(Diff(empty, With("c:Collection", "", type)));
        Assert.Empty(Diff(With("l:List", entry, type), With("c:Collection", entry, type)));
        foreach (var (before, after) in new[] { (none, empty), (empty, none) })
        {
            var change = Assert.Single(Diff(before, after));
            var property = Assert.Single(change.Properties);
            Assert.Equal((ItemKind.Workflow, "Empty list", "TextExpression." + name), (change.Item, property.Name, Source(property.Before ?? property.After)));
        }
        Assert.Equal([ItemKind.Workflow, name[0] == 'N' ? ItemKind.Import : ItemKind.Reference], Diff(With("l:List", entry, type), empty).Select(change => change.Item).Order());
        // Any other list does not load.
        Assert.NotEmpty(Diff(empty, With("l:List", "", "x:Int32")));
        // Both can be empty.
        string both = empty.Replace("<Sequence", string.Concat(new[] { "Namespaces", "References" }.Where(other => !name.StartsWith(other, StringComparison.Ordinal))
            .Select(other => $"<TextExpression.{other}ForImplementation><l:List x:TypeArguments=\"{(other[0] == 'N' ? "x:String" : "AssemblyReference")}\" /></TextExpression.{other}ForImplementation>")) + "<Sequence");
        Assert.Equal(2, Assert.Single(Diff(none, both)).Properties.Count);
    }

    // A package can have a type with the same short name as an argument.
    [Theory]
    [InlineData("InArgument(x:String)", "In", "String")]
    [InlineData("wf:InOutArgument(ui:Order)", "InOut", "Order")]
    [InlineData("OutArgument", "Out", "Object")]
    [InlineData("ui:InArgument(x:String)", "Property", "InArgument(String)")]
    [InlineData("InArgument(x:String)[]", "Property", "InArgument(String)[]")]
    [InlineData("InArgumentOptions", "Property", "InArgumentOptions")]
    [InlineData("InArgumentOptions(x:String)", "Property", "InArgumentOptions(String)")]
    public void OnlyTheArgumentsOfAWorkflowHaveADirection(string type, string direction, string display)
    {
        string text = Header.Replace("x:Class", "xmlns:wf=\"clr-namespace:System.Activities;assembly=System.Activities\" x:Class") + $"""<x:Members><x:Property Name="a" Type="{type}" /></x:Members><Sequence /></Activity>""";
        var argument = Assert.Single(WorkflowTree.Parse(text).Arguments);
        Assert.Equal((direction, display), (argument.Direction, argument.Type));
        Assert.Contains($"\n {(direction == "Property" ? "property" : direction.ToLowerInvariant())} a {display}\n", new Digest([], [new("Main.xaml", WorkflowTree.Parse(text), null)]).Write(4000));
    }

    [Fact]
    public void AnActivityThatChangesToThePropertyOfAnotherPackageMoved()
    {
        static string With(string prefix) => Header.Replace("x:Class", """xmlns:a="clr-namespace:One;assembly=One" xmlns:b="clr-namespace:Two;assembly=Two" x:Class""")
            + $"<Sequence DisplayName=\"Steps\"><{prefix}:Scope.Body>{Log("Log", "LogMessage_1")}</{prefix}:Scope.Body></Sequence></Activity>";
        var change = Assert.Single(Diff(With("a"), With("b")));
        Assert.Equal((ChangeKind.Moved, "Log"), (change.Kind, change.Name));
        Assert.Equal(["Steps ({clr-namespace:One;assembly=One}Scope.Body)"], change.OldContainer);
        Assert.Equal(["Steps ({clr-namespace:Two;assembly=Two}Scope.Body)"], change.Container);
    }

    // A merge can take a property from both sides. Such a file does not load, although each value in it is the old one.
    [Theory]
    [InlineData("Variables", """<Sequence DisplayName="Steps">$V<Sequence.Variables />$A$B</Sequence>""")]
    [InlineData("Variables", """<Sequence DisplayName="Steps"><Sequence.Variables />$A$B$V</Sequence>""")]
    [InlineData("DisplayName", """<Sequence DisplayName="Steps"><Sequence.DisplayName>Steps</Sequence.DisplayName>$V$A$B</Sequence>""")]
    [InlineData("DisplayName", """<Sequence DisplayName="Steps"><Sequence.DisplayName />$V$A$B</Sequence>""")]
    [InlineData("Activities", """<Sequence DisplayName="Steps">$A$V$B</Sequence>""")]
    [InlineData("Activities", """<Sequence DisplayName="Steps">$V$A<Sequence.Activities>$B</Sequence.Activities></Sequence>""")]
    [InlineData("x:Name", """<Sequence DisplayName="Steps" x:Name="a"><x:Name />$V$A$B</Sequence>""")]
    [InlineData(null, """<Sequence DisplayName="Steps">$A$B$V</Sequence>""")]
    [InlineData(null, """<Sequence>$V<Sequence.Activities>$A$B</Sequence.Activities><Sequence.DisplayName>Steps</Sequence.DisplayName></Sequence>""")]
    [InlineData(null, """<Sequence DisplayName="Steps">$V$A<!-- one -->$B<Sequence.Annotation /></Sequence>""")]
    public void APropertyThatIsSetTwiceIsReported(string? name, string sequence)
    {
        static string With(string text) => Header + text.Replace("$V", """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="a" /></Sequence.Variables>""")
            .Replace("$A", Log("One")).Replace("$B", Log("Two")) + "</Activity>";
        string before = With("""<Sequence DisplayName="Steps">$V$A$B</Sequence>""");
        foreach (var changes in new[] { Diff(before, With(sequence)), Diff(With(sequence), before) })
        {
            if (name == null) Assert.Empty(changes);
            else
            {
                var property = Assert.Single(Assert.Single(changes).Properties, property => property.Name == "Set twice");
                Assert.Equal(name, Source(property.Before ?? property.After));
            }
        }
    }

    // No reader of XAML accepts any attribute on a property, not even one that declares a namespace.
    [Theory]
    [InlineData("Sequence.Variables", "xml:space=\"preserve\"", "space", "preserve")]
    [InlineData("Sequence.Variables", "xmlns:q=\"urn:q\"", "xmlns:q", "urn:q")]
    [InlineData("Sequence.Variables", "xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"", "xmlns", "http://schemas.microsoft.com/netfx/2009/xaml/activities")]
    [InlineData("s:WorkflowViewState.ViewStateManager", "xmlns:q=\"urn:q\"", "xmlns:q", "urn:q")]
    public void AnAttributeOnAPropertyIsReported(string property, string attribute, string name, string value)
    {
        string With(string text) => Header + $"""<Sequence><{property} {text}><Variable x:TypeArguments="x:String" Name="a" /></{property}><WriteLine Text="One" /></Sequence></Activity>""";
        var changes = Diff(With(""), With(attribute));
        var change = Assert.Single(Assert.Single(changes).Properties);
        Assert.Equal((property.Split(':')[^1] + "." + name, value), (change.Name, Source(change.After)));
        // It is no problem on an object.
        Assert.Empty(Diff(With(""), With("").Replace("<WriteLine", $"<WriteLine {attribute}")));
    }

    // A robot has no designer. It only skips data of the designer whose prefix this list names, and does not load a file with others.
    [Fact]
    public void ThePrefixOfTheDesignerHasToBeIgnorable()
    {
        static string With(string? list, string id = "s:WorkflowViewState.IdRef=\"Sequence_1\"") => Header.Replace("x:Class",
            $"xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:c=\"clr-namespace:Custom;assembly=Custom\" {(list == null ? "" : $"mc:Ignorable=\"{list}\"")} x:Class") + $"<Sequence {id} /></Activity>";
        static (string Name, string Value) Change(string before, string after)
        {
            var property = Assert.Single(Assert.Single(Diff(before, after), change => change.Item == ItemKind.Workflow).Properties);
            return (property.Name, Source(property.After));
        }
        foreach (string? list in new[] { null, "" })
            Assert.Equal(("Not in mc:Ignorable", "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"), Change(With("s"), With(list)));
        // A robot can skip everything of a package that the list names.
        Assert.Equal(("mc:Ignorable", "clr-namespace:Custom;assembly=Custom"), Change(With("s"), With("s c")));
        Assert.Empty(Diff(With("s c"), With("c  s")));
        Assert.Empty(Diff(With("s", ""), With(null, "")));
        // The same for an element of the designer without any attribute.
        static string Element(string? list) => With(list, "").Replace("<Sequence  />", "<Sequence><s:Custom /></Sequence>");
        Assert.Contains("<s:Custom />", Element(null));
        Assert.Equal(("Not in mc:Ignorable", "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"), Change(Element("s"), Element(null)));
        Assert.Empty(Diff(Element("s"), Element("s")));
    }

    [Fact]
    public void ANameForTwoObjectsIsReported()
    {
        static string With(string second) => Header + $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" x:Name="one" Name="a" /><Variable x:TypeArguments="x:String" x:Name="{second}" Name="b" /></Sequence.Variables></Sequence></Activity>""";
        var change = Assert.Single(Diff(With("two"), With("one")));
        Assert.Equal((ItemKind.Variable, "b", "x:Name of another object"), (change.Item, change.Name, Assert.Single(change.Properties).Name));
        Assert.Empty(Diff(With("two"), With("three")));
    }

    // Labels do not count, but a file with anything else than a name for one does not load.
    [Theory]
    [InlineData("a", false)]
    [InlineData("__ReferenceID12", false)]
    [InlineData("\u00E4\u0300_1", false)]
    [InlineData("a b", true)]
    [InlineData("a ", true)]
    [InlineData("", true)]
    [InlineData("1a", true)]
    [InlineData("a.b", true)]
    [InlineData("[a]", true)]
    [InlineData("{x:Null}", true)]
    public void ALabelHasToBeAName(string label, bool differs)
    {
        static string With(string label) => Header + $"<Sequence><Delay x:Name=\"{label}\" /></Sequence></Activity>";
        foreach (var changes in new[] { Diff(With("one"), With(label)), Diff(With(label), With("one")) })
            Assert.Equal(differs ? ["x:Name"] : [], changes.SelectMany(change => change.Properties).Select(property => property.Name));
    }

    [Fact]
    public void AReferenceHasNoLabel()
    {
        static string With(string label) => Header + $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" x:Name="one" Name="a" /></Sequence.Variables><ui:Custom><ui:Custom.Any><x:Reference {label}>one</x:Reference></ui:Custom.Any></ui:Custom></Sequence></Activity>""";
        Assert.Empty(Diff(With(""), With("")));
        Assert.NotEmpty(Diff(With(""), With("x:Name=\"two\"")));
        Assert.NotEmpty(Diff(With("x:Name=\"two\""), With("")));
    }

    // A type has one namespace. With another one of the same assembly the file does not load.
    [Theory]
    [InlineData("System.Activities.Statements;assembly=System.Activities", false)]
    [InlineData("System.Activities;assembly=System.Activities", true)]
    [InlineData("System.Activities.Statements;assembly=UiPath.Workflow", true)]
    [InlineData("System.Activities.Statements", true)]
    public void AnActivityHasOneNamespace(string name, bool differs)
    {
        string other = Header.Replace("x:Class", $"xmlns:o=\"clr-namespace:{name}\" x:Class") + "<o:Sequence><Delay /></o:Sequence></Activity>";
        Assert.Equal(differs, Diff(Header + "<Sequence><Delay /></Sequence></Activity>", other).Count > 0);
        Assert.Equal(differs, Diff(other, Header + "<Sequence><Delay /></Sequence></Activity>").Count > 0);
    }

    private static string Log(string name, string? id = null, string message = "m") =>
        $"""<ui:LogMessage DisplayName="{name}" {(id == null ? "" : $"s:WorkflowViewState.IdRef=\"{id}\" ")}Message="{message}" />""";
    private static string Sequence(string? id, params string[] steps) =>
        $"""<Sequence DisplayName="{id ?? "Steps"}" {(id == null ? "" : $"s:WorkflowViewState.IdRef=\"{id}\"")}>{string.Concat(steps)}</Sequence>""";
    private static string Workflow(params string[] steps) => Header + Sequence("Sequence_1", steps) + "</Activity>";

    [Fact]
    public void OnlyTheActivityThatChangedItsPlaceMoved()
    {
        string[] steps = Enumerable.Range(1, 9).Select(i => Log($"Step {i}", $"LogMessage_{i}")).ToArray();
        var change = Assert.Single(Diff(Workflow(steps), Workflow([.. steps[1..], steps[0]])));
        Assert.Equal((ChangeKind.Moved, "Step 1"), (change.Kind, change.Name));
        Assert.Empty(change.Properties);

        // Into another container, together with a new value.
        var moved = Diff(Workflow(steps), Workflow([steps[0], Sequence("Sequence_2", Log("Step 2", "LogMessage_2", "other")), .. steps[2..]]));
        Assert.Equal([(ChangeKind.Added, "Sequence_2"), (ChangeKind.Moved, "Step 2")], moved.Select(item => (item.Kind, item.Name)));
        Assert.Equal(["Sequence_1"], moved[1].OldContainer);
        Assert.Equal(["Sequence_1", "Sequence_2"], moved[1].Container);
        Assert.Equal("Message", Assert.Single(moved[1].Properties).Name);
    }

    [Fact]
    public void AWrappedBlockMovesAsAWhole()
    {
        string block = Sequence("Sequence_2", Log("A", "LogMessage_1"), Log("B", "LogMessage_2"));
        var changes = Diff(Workflow(block), Workflow($"""<TryCatch DisplayName="Try" s:WorkflowViewState.IdRef="TryCatch_1"><TryCatch.Try>{block}</TryCatch.Try></TryCatch>"""));
        Assert.Equal([(ChangeKind.Added, "Try"), (ChangeKind.Moved, "Sequence_2")], changes.Select(item => (item.Kind, item.Name)));
        Assert.Equal(["Sequence_1", "Try (Try)"], changes[1].Container);
    }

    [Fact]
    public void ACopyWithTheSameIdIsTheAdditionAndNotTheOriginal()
    {
        string original = Log("Log", "LogMessage_1", "[a]");
        string other = Sequence("Sequence_2", Log("Other", "LogMessage_2"));
        // The copy stands in front of the original, in another container and in the same one.
        var elsewhere = Assert.Single(Diff(Workflow(other, original), Workflow(Sequence("Sequence_2", original, Log("Other", "LogMessage_2")), original)));
        Assert.Equal((ChangeKind.Added, "Sequence_2"), (elsewhere.Kind, elsewhere.Container[^1]));
        Assert.Equal(ChangeKind.Added, Assert.Single(Diff(Workflow(original), Workflow(original, original))).Kind);

        // The original changed too. The place still tells which one it is.
        var both = Diff(Workflow(other, original), Workflow(Sequence("Sequence_2", original, Log("Other", "LogMessage_2")), Log("Log", "LogMessage_1", "[b]")));
        Assert.Equal([(ChangeKind.Added, 2), (ChangeKind.Changed, 1)], both.Select(change => (change.Kind, change.Container.Count)));
        // And without the copy again.
        Assert.Equal(ChangeKind.Removed, Assert.Single(Diff(Workflow(original, original), Workflow(original))).Kind);
        Assert.Empty(Diff(Workflow(original, original), Workflow(original, original)));
    }

    [Fact]
    public void NewIdsForAllActivitiesAreNoChange()
    {
        string before = Workflow(Log("Start", "LogMessage_1", "a"), Log("End", "LogMessage_2", "b"));
        var added = Assert.Single(Diff(before, Workflow(Log("First", "LogMessage_1", "n"), Log("Start", "LogMessage_2", "a"), Log("End", "LogMessage_3", "b"))));
        Assert.Equal((ChangeKind.Added, "First"), (added.Kind, added.Name));

        string framework = File.ReadAllText(Fixture("Framework.xaml"));
        Assert.Empty(Diff(framework, System.Text.RegularExpressions.Regex.Replace(framework, "IdRef=\"([^\"]+)_(\\d+)\"", "IdRef=\"$1_9$2\"")));
        Assert.Empty(Diff(framework, System.Text.RegularExpressions.Regex.Replace(framework, "sap2010:WorkflowViewState.IdRef=\"[^\"]+\"", "")));
    }

    // A tool can also number the activities so that each one gets the ID of another one.
    [Fact]
    public void AnIdThatAnotherActivityHadSaysNothing()
    {
        static string Step(int id, string message) => Log("Log", $"LogMessage_{id}", message);
        static string Box(int id, params string[] steps) => Sequence($"Sequence_{id}", steps).Replace($"DisplayName=\"Sequence_{id}\"", "DisplayName=\"Box\"");
        static string Changes(string before, string after) => string.Join(", ", Diff(before, after).Select(change =>
            $"{change.Kind} {change.Name} {change.OldIdRef ?? change.IdRef} {string.Join(' ', change.Properties.Select(property => $"{Side(property.Before)}>{Side(property.After)}"))}"));
        static string Side(XamlValue? value) => value == null ? "" : Source(value);

        Assert.Equal("", Changes(Workflow(Step(1, "a"), Step(2, "b")), Workflow(Step(2, "a"), Step(1, "b"))));
        Assert.Equal("", Changes(Workflow(Step(1, "a"), Step(2, "a")), Workflow(Step(2, "a"), Step(1, "a"))));
        Assert.Equal("Added Log LogMessage_1 >n", Changes(Workflow(Step(1, "a"), Step(2, "b"), Step(3, "c")), Workflow(Step(1, "n"), Step(2, "a"), Step(3, "b"), Step(4, "c"))));
        Assert.Equal("Removed Log LogMessage_1 a>", Changes(Workflow(Step(1, "a"), Step(2, "b"), Step(3, "c"), Step(4, "d")), Workflow(Step(1, "b"), Step(2, "c"), Step(3, "d"))));
        // Also inside containers that changed.
        Assert.Equal("Changed Log LogMessage_2 b>n", Changes(Workflow(Box(1, Step(1, "a"), Step(2, "b")), Box(2, Step(3, "c"), Step(4, "d"))),
            Workflow(Box(2, Step(2, "a"), Step(1, "n")), Box(1, Step(4, "c"), Step(3, "d")))));

        // In all other cases the ID says what happened. The original of a copy changed, or one of two equal steps is gone.
        Assert.Equal("Changed Log LogMessage_1 a>n, Added Log LogMessage_2 >a", Changes(Workflow(Step(1, "a")), Workflow(Step(1, "n"), Step(2, "a"))));
        Assert.Equal("Removed Log LogMessage_1 a>", Changes(Workflow(Step(1, "a"), Step(2, "a")), Workflow(Step(2, "a"))));
        Assert.Equal("Changed Log LogMessage_1 a>b, Changed Log LogMessage_2 b>a", Changes(Workflow(Step(1, "a"), Step(2, "b")), Workflow(Step(1, "b"), Step(2, "a"))));
        Assert.Equal("Moved Box Sequence_1 ", Changes(Workflow(Box(1, Step(1, "a")), Box(2, Step(2, "b"))), Workflow(Box(2, Step(2, "b")), Box(1, Step(1, "a")))));
        Assert.Equal("Moved Log LogMessage_1 ", Changes(Workflow(Box(1, Step(1, "a")), Box(2)), Workflow(Box(1), Box(2, Step(1, "a")))));
    }

    [Fact]
    public void WithoutIdsTheNameAndThePlaceDecide()
    {
        string before = Workflow(Log("A", null, "1"), Log("B", null, "2"), Sequence(null, Log("C", null, "3")));
        var change = Assert.Single(Diff(before, Workflow(Log("A", null, "1"), Log("B", null, "9"), Sequence(null, Log("C", null, "3")))));
        Assert.Equal((ChangeKind.Changed, "B"), (change.Kind, change.Name));
        var renamed = Assert.Single(Diff(before, Workflow(Log("A", null, "1"), Log("New", null, "2"), Sequence(null, Log("C", null, "3")))));
        Assert.Equal(("DisplayName", "B", "New"), (renamed.Properties[0].Name, Source(renamed.Properties[0].Before), Source(renamed.Properties[0].After)));
        var moved = Assert.Single(Diff(before, Workflow(Log("A", null, "1"), Sequence(null, Log("C", null, "3"), Log("B", null, "2")))));
        Assert.Equal((ChangeKind.Moved, "B"), (moved.Kind, moved.Name));
    }

    // The branches of an Else If have neither an ID nor a name.
    [Fact]
    public void AnActivityThatChangesItsBranchMoved()
    {
        string text = File.ReadAllText(Fixture("ElseIf.xaml"));
        var document = XDocument.Parse(text);
        var blocks = document.Descendants().Where(element => element.Name.LocalName == "IfElseIfBlock").ToArray();
        Assert.Equal(2, blocks.Length);
        XElement Then(int index) => blocks[index].Elements().Last();

        // The content of both branches trades places.
        var (large, small) = (Then(0).Elements().Single(), Then(1).Elements().Single());
        large.Remove();
        small.ReplaceWith(large);
        Then(0).Add(small);
        var changes = Diff(text, document.ToString());
        Assert.Equal([(ChangeKind.Moved, "Small"), (ChangeKind.Moved, "Large")], changes.Select(change => (change.Kind, change.Name)));
        Assert.Equal(["Approve", "By amount (ElseIfs)", "IfElseIfBlock (Then)"], changes[0].Container);

        // Only one goes to the other branch, and the first branch stays behind without content.
        document = XDocument.Parse(text);
        blocks = [.. document.Descendants().Where(element => element.Name.LocalName == "IfElseIfBlock")];
        small = Then(1).Elements().Single();
        small.Remove();
        Then(0).Elements().Single().ReplaceWith(small);
        Assert.Contains(Diff(text, document.ToString()), change => (change.Kind, change.Name) == (ChangeKind.Moved, "Small"));

        // A new branch in front is one addition with its condition and moves nothing.
        document = XDocument.Parse(text);
        var first = document.Descendants().First(element => element.Name.LocalName == "IfElseIfBlock");
        first.AddBeforeSelf(XElement.Parse(first.ToString().Replace("1000", "5000").Replace("_1\"", "_8\"").Replace("_2\"", "_9\"").Replace("Large", "Huge").Replace("Ask the manager", "Ask the owner")));
        changes = Diff(text, document.ToString());
        Assert.Equal([(ChangeKind.Added, "IfElseIfBlock"), (ChangeKind.Added, "Huge"), (ChangeKind.Added, "Ask the owner")], changes.Select(change => (change.Kind, change.Name)));
        Assert.Equal(("Condition", "[amount > 5000]"), (changes[0].Properties[0].Name, Source(changes[0].Properties[0].After)));

        // An empty branch in front can keep the next one from running.
        document = XDocument.Parse(text);
        blocks = [.. document.Descendants().Where(element => element.Name.LocalName == "IfElseIfBlock")];
        Then(0).RemoveNodes();
        string empty = document.ToString();
        blocks[0].Remove();
        blocks[1].AddAfterSelf(blocks[0]);
        Assert.Equal((ChangeKind.Moved, "IfElseIfBlock"), Assert.Single(Diff(empty, document.ToString()).Select(change => (change.Kind, change.Name))));

        // Another condition is one change, and the order of the branches counts.
        var condition = Assert.Single(Diff(text, text.Replace("1000", "2000")));
        Assert.Equal((ChangeKind.Changed, "IfElseIfBlock", "Condition"), (condition.Kind, condition.Name, Assert.Single(condition.Properties).Name));
        document = XDocument.Parse(text);
        first = document.Descendants().First(element => element.Name.LocalName == "IfElseIfBlock");
        var second = first.ElementsAfterSelf().Single();
        first.Remove();
        second.AddAfterSelf(first);
        var moved = Assert.Single(Diff(text, document.ToString()));
        Assert.Equal((ChangeKind.Moved, "IfElseIfBlock"), (moved.Kind, moved.Name));
    }

    // Lists and delegates only carry activities. With several of them the place tells them apart.
    [Fact]
    public void AnActivityThatChangesItsDelegateMoved()
    {
        static string Handlers(string first, string second) => Workflow($"""
            <ui:Custom DisplayName="Custom"><ui:Custom.Handlers><ActivityAction>{first}</ActivityAction><ActivityAction>{second}</ActivityAction></ui:Custom.Handlers></ui:Custom>
            """);
        string a = Log("A", "LogMessage_1"), b = Log("B", "LogMessage_2"), c = Log("C", "LogMessage_3");
        var change = Assert.Single(Diff(Handlers(a, Sequence("Sequence_2", b, c)), Handlers(a, Sequence("Sequence_2", c, b))));
        Assert.Equal(ChangeKind.Moved, change.Kind);
        Assert.Equal([ChangeKind.Moved, ChangeKind.Moved], Diff(Handlers(a, b), Handlers(b, a)).Select(item => item.Kind));

        // An empty handler counts for the place, and a new one behind the first moves nothing.
        change = Assert.Single(Diff(Handlers(a, ""), Handlers("", a)));
        Assert.Equal((ChangeKind.Moved, "Custom (Handlers[1])"), (change.Kind, change.Container[^1]));
        string single = Handlers(a, b).Replace($"<ActivityAction>{b}</ActivityAction>", "");
        change = Assert.Single(Diff(single, Handlers(a, b)), change => change.Name != "Custom");
        Assert.Equal((ChangeKind.Added, "B"), (change.Kind, change.Name));
        // Next to an activity a handler is an item of the same list.
        string beside = Handlers("", "").Replace("</ui:Custom.Handlers>", a + "</ui:Custom.Handlers>");
        Assert.Equal(2, Diff(Handlers(a, ""), beside).Count(change => change is { Kind: ChangeKind.Added, Name: "ActivityAction" }));
        change = Assert.Single(Diff(beside, Handlers("", "").Replace("<ui:Custom.Handlers>", "<ui:Custom.Handlers>" + a)));
        Assert.Equal((ChangeKind.Moved, "A"), (change.Kind, change.Name));
    }

    // An activity that computes a value can also be a step. "10 / divisor" fails or not, depending on the step before it.
    [Theory]
    [InlineData("""<CSharpValue x:TypeArguments="x:Int32">10 / divisor</CSharpValue>""")]
    [InlineData("""<CSharpValue x:TypeArguments="x:Int32" DisplayName="Divide">10 / divisor</CSharpValue>""")]
    [InlineData("""<VisualBasicValue x:TypeArguments="x:Int32" ExpressionText="10 / divisor" />""")]
    [InlineData("""<VisualBasicReference x:TypeArguments="x:Int32" ExpressionText="Next(list)" />""")]
    [InlineData("""<Literal x:TypeArguments="x:Int32" Value="1" />""")]
    [InlineData("""<x:Reference>shared</x:Reference>""")]
    [InlineData("""<x:Static Member="ui:Steps.Common" />""")]
    [InlineData("""<x:String>text</x:String>""")]
    public void AnythingBetweenActivitiesHasItsPlace(string step)
    {
        string assign = """<Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="x:Int32">[divisor]</OutArgument></Assign.To></Assign>""", log = Log("A", "LogMessage_1");
        foreach (var (start, end) in new[] { ("<Sequence>", "</Sequence>"), ("<Parallel>", "</Parallel>"), ("<Sequence><Sequence.Activities>", "</Sequence.Activities></Sequence>"), ("<ui:Steps>", "</ui:Steps>") })
        {
            string Steps(params string[] steps) => Workflow(start + string.Concat(steps) + end);
            Assert.Empty(Diff(Steps(step, assign, log), Steps(step, assign, log)));
            Assert.Equal(ChangeKind.Moved, Assert.Single(Diff(Steps(step, assign, log), Steps(assign, step, log))).Kind);
            Assert.Equal(ChangeKind.Moved, Assert.Single(Diff(Steps(assign, step, log), Steps(assign, log, step))).Kind);
            Assert.Equal(ChangeKind.Added, Assert.Single(Diff(Steps(assign, log), Steps(assign, step, log))).Kind);
            if (start != "<ui:Steps>") Assert.Equal(ChangeKind.Added, Assert.Single(Diff(Steps(step), Steps(step, assign))).Kind);
        }
    }

    // Both references have the same type. Only what they lead to tells them apart.
    [Theory]
    [InlineData("Sequence")]
    [InlineData("Parallel")]
    public void TwoReferencesInAnotherOrderAreAChange(string list)
    {
        string Steps(string first, string second) => Workflow($"""
            <Sequence DisplayName="Main"><WriteLine x:Name="one" DisplayName="One" Text="1" /><WriteLine x:Name="two" DisplayName="Two" Text="2" />
            <{list} DisplayName="Again"><x:Reference>{first}</x:Reference><x:Reference>{second}</x:Reference></{list}></Sequence>
            """);
        Assert.Empty(Diff(Steps("one", "two"), Steps("one", "two")));
        var changes = Diff(Steps("one", "two"), Steps("two", "one"));
        Assert.NotEmpty(changes);
        Assert.All(changes, change => Assert.Equal("Reference", change.Type));
    }

    [Fact]
    public void AStepWithAKeyShowsItOnce()
    {
        static string Map(string values) => Workflow($"""<ui:Custom DisplayName="Map"><ui:Custom.Map><WriteLine x:Key="a" DisplayName="A" />{values}</ui:Custom.Map></ui:Custom>""");
        var change = Assert.Single(Diff(Map(""), Map("""<x:String x:Key="b">one</x:String>""")));
        Assert.Equal((ChangeKind.Added, "Value"), (change.Kind, change.Type));
        Assert.Equal(["Key", "Value"], change.Properties.Select(property => property.Name).Order());
    }

    [Fact]
    public void AnExpressionAsAStepIsShownLikeOneInAnArgument()
    {
        static string Steps(string code, string name = "") => Workflow($"""<Sequence DisplayName="Main"><CSharpValue x:TypeArguments="x:Int32"{name}>{code}</CSharpValue><VisualBasicValue x:TypeArguments="x:Int32" ExpressionText="{code}" /></Sequence>""");
        var values = Diff(Steps("10 / divisor"), Steps("20 / divisor")).Select(change => Assert.Single(change.Properties)).ToArray();
        Assert.All(values, value => Assert.Equal("ExpressionText", value.Name));
        Assert.Equal([(TextKind.CSharp, "10 / divisor"), (TextKind.VisualBasic, "10 / divisor")], values.Select(value => Assert.IsType<XamlText>(value.Before)).Select(value => (value.Kind, value.Text)));
        string text = new DiffText(markdown: false).Write(Report([.. Diff(Steps("a"), Steps("[a]"))]), null);
        Assert.Contains("ExpressionText: 'a' -> '[a]'", text);
        // The name is the only change then.
        var change = Assert.Single(Diff(Steps("1"), Steps("1", " DisplayName=\"One\"")));
        Assert.Equal("DisplayName", Assert.Single(change.Properties).Name);
        // Alone in a property it is the value of this property.
        static string Then(string code) => Workflow($"""<If DisplayName="Check"><If.Then><CSharpValue x:TypeArguments="x:Int32">{code}</CSharpValue></If.Then></If>""");
        change = Assert.Single(Diff(Then("1"), Then("2")));
        Assert.Equal(("Check", "Then"), (change.Name, Assert.Single(change.Properties).Name));
    }

    // The loader turns the text inside the element into a value, as for an argument. Only the attribute holds code.
    [Fact]
    public void TheTextInAVisualBasicElementIsNoCode()
    {
        static string Value(string content) => Workflow($"""<Assign DisplayName="Set"><Assign.Value><InArgument x:TypeArguments="x:String">{content}</InArgument></Assign.Value></Assign>""");
        const string text = """<VisualBasicValue x:TypeArguments="x:String">a + b</VisualBasicValue>""", code = """<VisualBasicValue x:TypeArguments="x:String" ExpressionText="a + b" />""";
        Assert.NotEmpty(Diff(Value(text), Value(code)));
        Assert.Empty(Diff(Value("[a + b]"), Value(code)));
        Assert.Empty(Diff(Value(code), Value("""<VisualBasicValue x:TypeArguments="x:String"><VisualBasicValue.ExpressionText>a + b</VisualBasicValue.ExpressionText></VisualBasicValue>""")));
    }

    // A list of objects can also hold texts. A reader of XAML keeps one space between a text and an object.
    [Fact]
    public void ASpaceBetweenATextAndAnObjectStays()
    {
        static string Rich(string content) => Workflow($"""<ui:Rich DisplayName="Rich">{content}</ui:Rich>""");
        const string line = """<WriteLine Text="a" />""";
        Assert.Empty(Diff(Rich($"one  two \n{line} three"), Rich($"\n  one two\n{line}\n three  ")));
        Assert.NotEmpty(Diff(Rich($"one {line}three"), Rich($"one{line}three")));
        Assert.NotEmpty(Diff(Rich($"one{line} three"), Rich($"one{line}three")));
        // Next to a property there is none.
        const string title = "<ui:Rich.Title>b</ui:Rich.Title>";
        Assert.Empty(Diff(Rich($"{title} one"), Rich($"{title}one")));
        Assert.Empty(Diff(Rich($"one {title}"), Rich($"one{title}")));
    }

    // Every activity can have imports of its own, and not only the workflow.
    [Fact]
    public void AListInAStandardActivityIsNoStep()
    {
        static string Delay(string import) => Workflow($"""
            <Delay DisplayName="Wait" Duration="00:00:01"><TextExpression.Namespaces><sco:Collection x:TypeArguments="x:String" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=System.Private.CoreLib"><x:String>System</x:String><x:String>{import}</x:String></sco:Collection></TextExpression.Namespaces></Delay>
            """);
        var change = Assert.Single(Diff(Delay("System.IO"), Delay("System.Linq")));
        Assert.Equal((ChangeKind.Changed, "Wait"), (change.Kind, change.Name));
        Assert.EndsWith("TextExpression.Namespaces.content[1]", Assert.Single(change.Properties).Name);
    }

    // Two kinds of blocks of a library, and only one of them holds an activity.
    [Fact]
    public void ABlockWithoutActivitiesKeepsItsPlaceBetweenOthers()
    {
        static string Blocks(params string[] blocks) => Workflow($"""<ui:Blocks DisplayName="Blocks"><ui:Blocks.Items>{string.Concat(blocks)}</ui:Blocks.Items></ui:Blocks>""");
        string steps = $"<ui:Block>{Log("A", "LogMessage_1")}</ui:Block>", stop = "<ui:Stop When=\"[a]\" />", other = $"<ui:Block>{Log("B", "LogMessage_2")}</ui:Block>";
        var change = Assert.Single(Diff(Blocks(steps, stop, other), Blocks(stop, steps, other)));
        Assert.Equal(ChangeKind.Moved, change.Kind);
    }

    // A container of a library that nobody knows. The step in the middle has neither an ID nor a name.
    [Fact]
    public void AnUnnamedStepBetweenOthersKeepsItsPlace()
    {
        static string Steps(params string[] steps) => Workflow($"""<ui:Custom DisplayName="Custom">{string.Concat(steps)}</ui:Custom>""");
        const string unnamed = "<ui:Beep Tone=\"[2]\" />";
        string a = Log("A", "LogMessage_1"), b = Log("B", "LogMessage_2");
        var change = Assert.Single(Diff(Steps(a, unnamed, b), Steps(a, b, unnamed)));
        Assert.Equal((ChangeKind.Moved, "Beep"), (change.Kind, change.Name));
        change = Assert.Single(Diff(Steps(a, unnamed, b), Steps(a, unnamed.Replace('2', '3'), b)));
        Assert.Equal((ChangeKind.Changed, "Tone"), (change.Kind, Assert.Single(change.Properties).Name));
    }

    // Studio writes one activity. A merge can leave more of them behind.
    [Fact]
    public void AFileWithSeveralRootActivitiesIsStillCompared()
    {
        static string Roots(params string[] names) => Header + string.Concat(names.Select(name => $"""<Sequence DisplayName="{name}" />""")) + "</Activity>";
        Assert.Empty(Diff(Roots("A", "B", "C"), Roots("A", "B", "C")));
        Assert.NotEmpty(Diff(Roots("A", "B", "C"), Roots("A", "B")));
        Assert.NotEmpty(Diff(Roots("A", "B", "C"), Roots("A", "C", "B")));
        Assert.NotEmpty(Diff(Roots("A"), Roots("A", "B", "C")));
    }

    // Each of these files fails at the start of the job.
    [Fact]
    public void AStateMachineShowsWhatIsMissingInItsList()
    {
        string text = File.ReadAllText(Fixture("Framework.xaml"));
        var document = XDocument.Parse(text);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var state = document.Descendants(x + "Reference").First(element => element.Parent!.Name.LocalName == "StateMachine");
        string name = state.Value;
        state.AddAfterSelf(new XElement(state));
        var change = Assert.Single(Diff(text, document.ToString()));
        Assert.Equal(("In the list of states", "2 times"), (Assert.Single(change.Properties).Name, Source(change.Properties[0].After)));
        state.ElementsAfterSelf().First().Remove();
        state.Remove();
        change = Assert.Single(Diff(text, document.ToString()));
        Assert.Equal((ChangeKind.Changed, "State", "0 times"), (change.Kind, change.Type, Source(Assert.Single(change.Properties).After)));
        // The list names a state that does not exist.
        Assert.Contains(Diff(text, text.Replace($"<x:Reference>{name}</x:Reference>", "<x:Reference>__ReferenceID99</x:Reference>")),
            change => change.Properties.Any(property => property.After is XamlReference { Name: "__ReferenceID99", Target: null }));
    }

    // The label of a reference can also stand for an object that is no activity.
    [Fact]
    public void AReferenceFollowsTheContentOfItsTarget()
    {
        static string With(string first, string second) => Workflow($"""
            <ui:Custom DisplayName="Custom"><ui:Custom.One><ui:Settings {first}Value="1" /></ui:Custom.One><ui:Custom.Two><ui:Settings {second}Value="2" /></ui:Custom.Two><ui:Custom.Used><x:Reference>a</x:Reference></ui:Custom.Used></ui:Custom>
            """);
        var change = Assert.Single(Diff(With("x:Name=\"a\" ", ""), With("", "x:Name=\"a\" ")));
        Assert.Equal("Used", Assert.Single(change.Properties).Name);
        Assert.Empty(Diff(With("x:Name=\"a\" ", ""), With("x:Name=\"a\" ", "")));
    }

    // A serializer numbers the names again and defines a shared object where it meets it first.
    [Fact]
    public void AReferenceLeadsToTheSameObjectUnderAnyName()
    {
        static string With(string content) => Workflow($"""<ui:Custom DisplayName="Custom">{content}</ui:Custom>""");
        static string Part(string name, string content) => $"<ui:Custom.{name}>{content}</ui:Custom.{name}>";
        static string Settings(string label, string name = "Main") => $"""<ui:Settings x:Name="{label}" Name="{name}"><ui:Settings.More><ui:Rule Name="First" /><ui:Rule Name="Second" /></ui:Settings.More></ui:Settings>""";
        const string a = "<x:Reference>a</x:Reference>", b = "<x:Reference>b</x:Reference>";
        string one = With(Part("One", Settings("a")) + Part("Two", Settings("b", "Other")) + Part("Used", a));
        Assert.Empty(Diff(one, With(Part("One", Settings("b")) + Part("Two", Settings("a", "Other")) + Part("Used", b))));
        Assert.Empty(Diff(one, With(Part("One", a) + Part("Two", Settings("b", "Other")) + Part("Used", Settings("a")))));
        Assert.Empty(Diff(one, With(Part("One", Settings("a")) + Part("Two", Settings("b", "Other")) + """<ui:Custom.Used><x:Reference Name="a" /></ui:Custom.Used>""")));
        // An object with the same content in a new place is still the only one like it.
        var moved = Assert.Single(Diff(one, With(Part("Three", Settings("a")) + Part("Two", Settings("b", "Other")) + Part("Used", a))));
        Assert.DoesNotContain(moved.Properties, property => property.Name == "Used");

        static string Name(string property, string content) => Assert.Single(Assert.Single(Diff(content.Split('|')[0], content.Split('|')[1])).Properties, change => change.Name == property).Name;
        Name("Used", one + "|" + With(Part("One", Settings("a")) + Part("Two", Settings("b", "Other")) + Part("Used", b)));
        // Two objects with the same content are two objects. Only their places tell them apart.
        string two = With(Part("One", Settings("a")) + Part("Two", Settings("b")) + Part("Used", a));
        Assert.Empty(Diff(two, With(Part("One", Settings("b")) + Part("Two", Settings("a")) + Part("Used", b))));
        Name("Used", two + "|" + With(Part("One", Settings("a")) + Part("Two", Settings("b")) + Part("Used", b)));
        Name("Used", one + "|" + With(Part("One", Settings("a")) + Part("Two", Settings("b", "Other")) + Part("Used", Settings("c"))));
        // An unknown label is all that the file says.
        string unknown = With(Part("Used", a));
        Assert.Empty(Diff(unknown, unknown));
        Name("Used", unknown + "|" + With(Part("Used", b)));
        Name("Used", one + "|" + one.Replace(a, "<x:Reference>c</x:Reference>"));
    }

    // Only one of the places has the object itself, and its texts can look the same as before.
    [Fact]
    public void AMovedDefinitionIsComparedWithTheOldOne()
    {
        static string With(string one, string two, string other = "") => Workflow($"""<ui:Custom DisplayName="Custom">{other}<ui:Custom.One>{one}</ui:Custom.One><ui:Custom.Two>{two}</ui:Custom.Two></ui:Custom>""");
        static string Settings(string value, string label = "a") => $"""<ui:Settings x:Name="{label}"><ui:Settings.Value>{value}</ui:Settings.Value></ui:Settings>""";
        static string To(string label) => $"<x:Reference>{label}</x:Reference>";
        static void Reports(string before, string after, params string[] names)
        {
            Assert.Equal(names, Assert.Single(Diff(before, after)).Properties.Select(property => property.Name));
            Assert.NotEmpty(Diff(after, before));
        }
        const string number = "<x:Int32>5</x:Int32>", text = "<x:String>5</x:String>";

        Assert.Empty(Diff(With(Settings(number), To("a")), With(To("a"), Settings(number))));
        Reports(With(Settings(number), To("a")), With(To("a"), Settings(text)), "One", "Two.Value type");
        const string note = " xmlns:p=\"http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation\" p:Annotation.AnnotationText=\"note\"";
        Reports(With(Settings(number), To("a")), With(To("a"), Settings(number).Replace("x:Name=\"a\"", $"x:Name=\"a\"{note}")), "One", "Two.Annotation");

        // The object refers to another one.
        string targets = $"<ui:Custom.First>{Settings("1", "f")}</ui:Custom.First><ui:Custom.Last>{Settings("2", "l")}</ui:Custom.Last>";
        Assert.Empty(Diff(With(Settings(To("f")), To("a"), targets), With(To("a"), Settings(To("f")), targets)));
        Reports(With(Settings(To("f")), To("a"), targets), With(To("a"), Settings(To("l")), targets), "One", "Two.Value");
        // Both definitions moved, with and without a change in the object behind the other one.
        Assert.Empty(Diff(With(Settings(Settings(number, "b")), To("a"), $"<ui:Custom.Third>{To("b")}</ui:Custom.Third>"),
            With(To("a"), Settings(To("b")), $"<ui:Custom.Third>{Settings(number, "b")}</ui:Custom.Third>")));
        Reports(With(Settings(Settings(number, "b")), To("a"), $"<ui:Custom.Third>{To("b")}</ui:Custom.Third>"),
            With(To("a"), Settings(To("b")), $"<ui:Custom.Third>{Settings(text, "b")}</ui:Custom.Third>"), "Third.Value type", "One", "Two.Value");

        // Objects can refer to themselves or to each other.
        static string Circle(string value) => $"""<ui:Settings x:Name="a"><ui:Settings.Self>{To("a")}</ui:Settings.Self><ui:Settings.Next><ui:Settings x:Name="b"><ui:Settings.Back>{To("a")}</ui:Settings.Back><ui:Settings.Value>{value}</ui:Settings.Value></ui:Settings></ui:Settings.Next></ui:Settings>""";
        Assert.Empty(Diff(With(Circle(number), To("a")), With(To("a"), Circle(number))));
        Assert.Contains("Two.Next.Value type", Assert.Single(Diff(With(Circle(number), To("a")), With(To("a"), Circle(text)))).Properties.Select(property => property.Name));
    }

    // A tool numbered both steps again, and the serializer now defines their settings in the other one.
    [Fact]
    public void ADefinitionThatMovesDoesNotHideNewNumbers()
    {
        const string definition = """<ui:Settings x:Name="a" Value="1" />""", reference = "<x:Reference>a</x:Reference>";
        static string Step(int id, string text, string settings) =>
            $"""<ui:Custom DisplayName="Step" Text="{text}" s:WorkflowViewState.IdRef="Custom_{id}"><ui:Custom.Settings>{settings}</ui:Custom.Settings></ui:Custom>""";
        string before = Workflow(Sequence("Sequence_1", Step(1, "a", definition), Step(2, "b", reference)));
        Assert.Empty(Diff(before, Workflow(Sequence("Sequence_1", Step(2, "a", reference), Step(1, "b", definition)))));
        // They really trade their places here.
        Assert.Equal(ChangeKind.Moved, Assert.Single(Diff(before, Workflow(Sequence("Sequence_1", Step(2, "b", definition), Step(1, "a", reference))))).Kind);
    }

    [Fact]
    public void ADictionaryBehindAReferenceHasNoOrder()
    {
        static string With(string type, params string[] items) => Workflow($"""
            <ui:Custom DisplayName="Custom"><ui:Custom.One><ui:Settings x:Name="a"><ui:Settings.Values><scg:{type}>{string.Concat(items)}</scg:{type.Split(' ')[0]}></ui:Settings.Values></ui:Settings></ui:Custom.One><ui:Custom.Used><x:Reference>a</x:Reference></ui:Custom.Used></ui:Custom>
            """).Replace("x:Class", "xmlns:scg=\"clr-namespace:System.Collections.Generic;assembly=mscorlib\" x:Class");
        const string from = """<x:String x:Key="From">a</x:String>""", to = """<x:String x:Key="To">b</x:String>""";
        const string headers = "Dictionary x:TypeArguments=\"x:String, x:String\"", lines = "List x:TypeArguments=\"x:String\"";
        Assert.Empty(Diff(With(headers, from, to), With(headers, to, from)));
        Assert.Equal(["One.Values.content[\"From\"]", "One.Values.content[\"To\"]", "Used"], Assert.Single(Diff(With(headers, from, to),
            With(headers, from.Replace(">a<", ">b<"), to.Replace(">b<", ">a<")))).Properties.Select(property => property.Name));
        // A list has an order.
        const string first = "<x:String>a</x:String>", second = "<x:String>b</x:String>";
        Assert.Contains("Used", Assert.Single(Diff(With(lines, first, second), With(lines, second, first))).Properties.Select(property => property.Name));
        // It ignores keys, so they are no sign of a dictionary.
        Assert.Equal(["One.Values.content order", "Used"], Assert.Single(Diff(With(lines, from, to), With(lines, to, from))).Properties.Select(property => property.Name));
    }

    // XAML ignores a key in a list and runs the activities in their order.
    [Fact]
    public void AKeyDoesNotHideANewOrderOfActivities()
    {
        static string Step(string key, string id) => $"""<WriteLine x:Key="{key}" s:WorkflowViewState.IdRef="{id}" Text="{key}" />""";
        static string With(string owner, params string[] steps) => Workflow($"<{owner}>{string.Concat(steps)}</{owner.Split(' ')[0]}>");
        string one = Step("a", "WriteLine_1"), two = Step("b", "WriteLine_2");
        foreach (string owner in new[] { "Sequence", "Parallel", "ui:Custom" })
        {
            var change = Assert.Single(Diff(With(owner, one, two), With(owner, two, one)));
            Assert.Equal((ChangeKind.Moved, "WriteLine"), (change.Kind, change.Name));
            Assert.NotEqual(Print(With(owner, one, two)), Print(With(owner, two, one)));
        }
        const string cases = "Switch x:TypeArguments=\"x:String\"";
        Assert.Empty(Diff(With(cases, one, two), With(cases, two, one)));
        Assert.Equal(Print(With(cases, one, two)), Print(With(cases, two, one)));
        // The same for the values of an activity.
        static string Values(string type, params string[] items) => Workflow($"<{type}><{type}.Arguments>{string.Concat(items)}</{type}.Arguments></{type}>");
        const string from = """<InArgument x:TypeArguments="x:String" x:Key="From" />""", to = """<InArgument x:TypeArguments="x:String" x:Key="To" />""";
        Assert.NotEqual(Print(Values("ui:Custom", from, to)), Print(Values("ui:Custom", to, from)));
        Assert.Equal(Print(Values("ui:InvokeCode", from, to)), Print(Values("ui:InvokeCode", to, from)));

        static (int, int) Print(string text) => NodeMatch.Fingerprint(WorkflowTree.Parse(text))!.Value;
    }

    // Nobody can see here whether the property of a package is a list or a dictionary.
    [Theory]
    [InlineData("ui:InvokeWorkflowFile", false)]
    [InlineData("ui:InvokeCode", false)]
    [InlineData("core:InvokeWorkflowFile", false)]
    [InlineData("core:InvokeCode", false)]
    [InlineData("ui:Custom", true)]
    [InlineData("other:InvokeCode", true)]
    public void ANewOrderOfNamedArgumentsCountsOnlyIfItCanHaveAnEffect(string type, bool counts)
    {
        string With(params string[] names) => Workflow($"<{type} xmlns:core=\"clr-namespace:UiPath.Core.Activities;assembly=UiPath.System.Activities\" xmlns:other=\"clr-namespace:Other;assembly=Other\"><{type}.Arguments>" +
            $"{string.Concat(names.Select(name => $"<InArgument x:TypeArguments=\"x:String\" x:Key=\"{name}\">{name}</InArgument>"))}</{type}.Arguments></{type}>");
        var changes = Diff(With("a", "b", "c", "d"), With("a", "c", "new", "b"));
        Assert.Equal(["Arguments[\"new\"]", "Arguments[\"d\"]", .. counts ? ["Arguments order"] : Array.Empty<string>()], Assert.Single(changes).Properties.Select(property => property.Name));
        if (counts) Assert.Equal(("a, b, c", "a, c, b"), changes[0].Properties[^1] is var order ? (Source(order.Before), Source(order.After)) : default);
        Assert.Empty(Diff(With("a", "b"), With("a", "b")));
        Assert.Equal(counts ? 1 : 0, Diff(With("a", "b"), With("b", "a")).Count);
    }

    // Both loops have an item with the same name and type, so only the place says which one a step writes.
    [Fact]
    public void AReferenceToTheItemOfAnotherLoopIsAChange()
    {
        string text = File.ReadAllText(Fixture("References.xaml"));
        string other = text.Replace("Argument=\"{x:Reference __ReferenceID1}\"", "Argument=\"{x:Reference X}\"").Replace("Argument=\"{x:Reference __ReferenceID0}\"", "Argument=\"{x:Reference __ReferenceID1}\"").Replace("{x:Reference X}", "{x:Reference __ReferenceID0}");
        Assert.NotEqual(text, other);
        Assert.Equal(["Each line", "Each word"], Diff(text, other).Select(change => change.Name).Order());
    }

    [Fact]
    public void AStepOfAFlowchartReportsItsConnections()
    {
        string text = File.ReadAllText(Fixture("Flowchart.xaml"));
        // Both kinds now lead to the letter.
        var changes = Diff(text, text.Replace("<x:Reference>__ReferenceID3<x:Key>mail</x:Key></x:Reference>", "<x:Reference>__ReferenceID4<x:Key>mail</x:Key></x:Reference>"));
        var change = Assert.Single(changes);
        Assert.Equal(("By kind", "Cases[\"mail\"]"), (change.Name, change.Properties[0].Name));
        Assert.Equal(("Log unknown", "Log letter"), (((XamlReference)change.Properties[0].Before!).Label, ((XamlReference)change.Properties[0].After!).Label));
    }

    [Fact]
    public void ACaseReportsItsValue()
    {
        static string Cases(string cases) => Workflow($"""<Switch x:TypeArguments="x:String" DisplayName="Kind" Expression="[kind]">{cases}</Switch>""");
        const string mail = """<WriteLine x:Key="mail" DisplayName="Mail" Text="a" />""";
        var added = Assert.Single(Diff(Cases(mail), Cases(mail + """<WriteLine x:Key="letter" DisplayName="Letter" Text="b" />""")));
        Assert.Equal((ChangeKind.Added, "Letter", "Key", "letter"), (added.Kind, added.Name, added.Properties[0].Name, Source(added.Properties[0].After)));
        var changed = Assert.Single(Diff(Cases(mail), Cases(mail.Replace("mail", "post"))));
        Assert.Equal((ChangeKind.Changed, "Key", "mail", "post"), (changed.Kind, changed.Properties[0].Name, Source(changed.Properties[0].Before), Source(changed.Properties[0].After)));

        // The cases are a dictionary. Their order has no effect, but the value of each one has.
        const string letter = """<WriteLine x:Key="letter" DisplayName="Letter" Text="b" />""";
        Assert.Empty(Diff(Cases(mail + letter), Cases(letter + mail)));
        var traded = Diff(Cases(mail + letter), Cases(mail.Replace("\"mail\"", "\"letter\"") + letter.Replace("\"letter\"", "\"mail\"")));
        Assert.Equal([("Mail", "mail", "letter"), ("Letter", "letter", "mail")], traded.Select(change => (change.Name, Source(change.Properties[0].Before), Source(change.Properties[0].After))));
        // Without a name and an ID, only the value tells two cases apart.
        static string Case(string key, string text) => $"""<WriteLine x:Key="{key}" Text="{text}" />""";
        Assert.Equal([("a", "c"), ("b", "d")], Diff(Cases(Case("mail", "a") + Case("letter", "b")), Cases(Case("letter", "d") + Case("mail", "c")))
            .Select(change => Assert.Single(change.Properties)).Select(text => (Source(text.Before), Source(text.After))).Order());
    }

    [Fact]
    public void ALiteralAndAnExpressionWithTheSameCharactersDiffer()
    {
        static string Value(string content) => Workflow($"""<Assign DisplayName="Set"><Assign.Value><InArgument x:TypeArguments="x:String">{content}</InArgument></Assign.Value></Assign>""");
        const string code = """<c:CSharpValue x:TypeArguments="x:String" xmlns:c="clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities">name</c:CSharpValue>""";
        var change = Assert.Single(Diff(Value("name"), Value(code)));
        string text = new DiffText(markdown: false).Write(Report(change), null);
        Assert.Contains("'name' (text) -> 'name' (C# expression)", text);
        Assert.Empty(Diff(Value("[name]"), Value("""<v:VisualBasicValue x:TypeArguments="x:String" ExpressionText="name" xmlns:v="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities" />""")));
        Assert.Empty(Diff(Value(code), Value("""<CSharpValue x:TypeArguments="x:String">name</CSharpValue>""")));
    }

    // An output needs a place to write to, and the same characters can also be a value. Such a file does not load.
    [Theory]
    [InlineData("CSharpValue", "CSharpReference")]
    [InlineData("VisualBasicValue", "VisualBasicReference")]
    public void AValueIsNoReference(string value, string reference)
    {
        static string Argument(string argument, string expression) => Workflow($"""<Assign DisplayName="Set"><Assign.To><{argument} x:TypeArguments="x:Int32"><{expression} x:TypeArguments="x:Int32" ExpressionText="total" /></{argument}></Assign.To></Assign>""");
        static string Bare(string expression) => Workflow($"""<ui:Custom DisplayName="Set"><ui:Custom.To><{expression} x:TypeArguments="x:Int32" ExpressionText="total" /></ui:Custom.To></ui:Custom>""");
        var pairs = new[] { "InArgument", "OutArgument", "InOutArgument" }.Select(argument => (Argument(argument, value), Argument(argument, reference))).Append((Bare(value), Bare(reference)));
        foreach (var (first, second) in pairs)
            foreach (var (before, after) in new[] { (first, second), (second, first) })
                Assert.Equal("To type", Assert.Single(Assert.Single(Diff(before, after)).Properties).Name);
        Assert.NotEmpty(Diff(Bare(value), Bare(value).Replace("x:Int32", "x:Int64")));

        // Brackets in an attribute are the Visual Basic expression that fits.
        if (value[0] == 'C') return;
        string attribute = Workflow("""<Assign DisplayName="Set" To="[total]" />""");
        Assert.Empty(Diff(attribute, Argument("OutArgument", reference)));
        Assert.NotEmpty(Diff(attribute, Argument("OutArgument", value)));
        Assert.Empty(Diff(attribute, Argument("InArgument", value)));
        Assert.NotEmpty(Diff(attribute, Argument("InArgument", reference)));
        attribute = Workflow("""<ui:Custom DisplayName="Set" To="[total]" />""");
        Assert.Empty(Diff(attribute, Bare(value)));
        Assert.NotEmpty(Diff(attribute, Bare(reference)));
    }

    // Studio writes the number 5 as an element for a property that takes any object, and the text 5 as an attribute.
    [Fact]
    public void ANumberIsNoText()
    {
        static string With(string attribute, string element = "") => Workflow($"""<Sequence><ui:Custom DisplayName="Custom" {attribute}>{element}</ui:Custom></Sequence>""");
        static string Any(string type) => With("", $"<ui:Custom.Any><x:{type}>5</x:{type}></ui:Custom.Any>");
        string[] texts = [With("Any=\"5\""), Any("Int32"), Any("Int64"), Any("Double")];
        foreach (string before in texts)
            foreach (string after in texts)
                Assert.Equal(before == after ? [] : ["Any type"], Diff(before, after).SelectMany(change => change.Properties).Select(property => property.Name));
        Assert.Empty(Diff(texts[0], Any("String")));
        Assert.Empty(Diff(With("Any=\"\""), With("", "<ui:Custom.Any><x:String></x:String></ui:Custom.Any>")));
        Assert.NotEmpty(Diff(With("Any=\"\""), With("", "<ui:Custom.Any><x:Int32 /></ui:Custom.Any>")));
        // A literal in an argument has the type of the argument.
        static string In(string content) => With("", $"""<ui:Custom.In><InArgument x:TypeArguments="x:Int32">{content}</InArgument></ui:Custom.In>""");
        Assert.Empty(Diff(With("In=\"5\""), In("5")));
        Assert.Empty(Diff(In("5"), In("""<Literal x:TypeArguments="x:Int32" Value="5" />""")));
        Assert.NotEmpty(Diff(In("5"), In("""<Literal x:TypeArguments="x:Int64" Value="5" />""")));
        Assert.NotEmpty(Diff(In("5"), In("<x:Int32>5</x:Int32>")));
        // A file in which such a type has no type argument, or more than one, does not load.
        foreach (string types in new[] { "", """x:TypeArguments="" """, """x:TypeArguments="x:Int32, x:Int64" """, """x:TypeArguments="1" """ })
        {
            Assert.NotEmpty(Diff(With("In=\"5\""), With("", $"<ui:Custom.In><InArgument {types}>5</InArgument></ui:Custom.In>")));
            Assert.NotEmpty(Diff(With("In=\"{x:Null}\""), With("", $"<ui:Custom.In><InArgument {types} /></ui:Custom.In>")));
            Assert.NotEmpty(Diff(In("5"), In($"<Literal {types} Value=\"5\" />")));
            Assert.NotEmpty(Diff(In("[a]"), In($"<VisualBasicValue {types} ExpressionText=\"a\" />")));
            Assert.NotEmpty(Diff(In("""<CSharpValue x:TypeArguments="x:Int32">a</CSharpValue>"""), In($"<CSharpValue {types}>a</CSharpValue>")));
        }
        // A member has the value of a field and not its name.
        Assert.Equal("Kind", Assert.Single(Assert.Single(Diff(With("Kind=\"{x:Static ui:Level.Info}\""), With("Kind=\"{x:Type ui:Level.Info}\""))).Properties).Name);
        Assert.Empty(Diff(With("Kind=\"{x:Static ui:Level.Info}\""), With("", "<ui:Custom.Kind><x:Static Member=\"ui:Level.Info\" /></ui:Custom.Kind>")));
    }

    // The loader skips spaces around the name of a type. It finds no member with a space in its name.
    [Fact]
    public void SpacesAroundTheNameOfATypeHaveNoMeaning()
    {
        static string Kind(string value) => Workflow($"""<ui:Custom DisplayName="Custom"><ui:Custom.Kind>{value}</ui:Custom.Kind></ui:Custom>""");
        Assert.Empty(Diff(Kind("""<x:Static Member="ui:Level.Info" />"""), Kind("""<x:Static Member=" ui:Level.Info" />""")));
        foreach (string other in new[] { "ui:Level.Info ", "ui:Level. Info", "ui:Level.In fo" })
            Assert.NotEmpty(Diff(Kind("""<x:Static Member="ui:Level.Info" />"""), Kind($"""<x:Static Member="{other}" />""")));
        foreach (string same in new[] { " ui:Level", "ui:Level ", " ui:Level " })
            Assert.Empty(Diff(Kind("""<x:Type TypeName="ui:Level" />"""), Kind($"""<x:Type TypeName="{same}" />""")));
    }

    [Theory]
    [InlineData("Key type", "<x:Key><x:Int32>1</x:Int32></x:Key>", "<x:Key><x:String>1</x:String></x:Key>")]
    [InlineData("Key", "<x:Key><x:Null /></x:Key>", "<x:Key><x:String></x:String></x:Key>")]
    [InlineData("x:Key.content", "<x:Key><ui:Level>Info</ui:Level></x:Key>", "<x:Key><ui:Level>Warn</ui:Level></x:Key>")]
    public void AKeyHasAType(string property, string before, string after)
    {
        static string Case(string key) => Workflow($"""<Switch x:TypeArguments="x:Object" DisplayName="Kind"><WriteLine DisplayName="One">{key}</WriteLine></Switch>""");
        Assert.Equal(property, Assert.Single(Assert.Single(Diff(Case(before), Case(after))).Properties).Name);
        // Both can stand in one list.
        string both = Case(before).Replace("</Switch>", $"""<WriteLine DisplayName="Two">{after}</WriteLine></Switch>""");
        Assert.Equal(["One", "Two"], Diff(both, both.Replace(before, "-").Replace(after, before).Replace("-", after)).Select(change => change.Name).Order());
        // The same keys in a dictionary of values.
        static string Map(string first, string second) => Workflow($"""<Sequence><ui:Custom DisplayName="Custom"><ui:Custom.Map><x:String>a{first}</x:String><x:String>b{second}</x:String></ui:Custom.Map></ui:Custom></Sequence>""");
        Assert.NotEmpty(Diff(Map(before, after), Map(after, before)));
    }

    // Only the activity knows that such a text is the name of a type.
    [Fact]
    public void APrefixForAnotherNamespaceIsAChange()
    {
        static string With(string library, string text) => Header.Replace("x:Class", $"xmlns:o=\"clr-namespace:Orders;assembly={library}\" x:Class") + $"""<Sequence><ui:Custom DisplayName="Custom" Kind="{text}" /></Sequence></Activity>""";
        foreach (string text in new[] { "o:Order", "x:String, o:Order", "x:List(o:Order)", "{}{o:Order}" })
        {
            var change = Assert.Single(Assert.Single(Diff(With("A", text), With("B", text))).Properties);
            Assert.Equal(("Kind namespace", "clr-namespace:Orders;assembly=A", "clr-namespace:Orders;assembly=B"), (change.Name, Source(change.Before), Source(change.After)));
        }
        // These are no names.
        foreach (string text in new[] { "Order", "in:Order", "o: Order", "o:1", ":Order", "[o:Order]" }) Assert.Empty(Diff(With("A", text), With("B", text)));
    }

    // A string is no name of a type. Only .NET's activities and the elements around a text say that a property takes one.
    [Theory]
    [InlineData("""<WriteLine Text="o:Order" />""")]
    [InlineData("""<WriteLine><WriteLine.Text>o:Order</WriteLine.Text></WriteLine>""")]
    [InlineData("""<InvokeMethod TargetType="x:String" MethodName="o:Order" />""")]
    [InlineData("""<Assign Value="o:Order" x:TypeArguments="x:String" To="[a]" />""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable Name="a" Default="o:Order" x:TypeArguments="x:String" /></Sequence.Variables></Sequence>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><InArgument x:TypeArguments="x:String">o:Order</InArgument></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><InArgument x:TypeArguments="x:String"><Literal x:TypeArguments="x:String" Value="o:Order" /></InArgument></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><Literal x:TypeArguments="x:String" Value="{}o:Order" /></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><InArgument x:TypeArguments="x:String"><Literal x:TypeArguments="x:String" Value="[o:Order]" /></InArgument></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><Literal x:TypeArguments="x:String" x:Name="b" Value="o:Order" /></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><x:String>o:Order</x:String></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><x:String x:Name="b">o:Order</x:String></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<Switch x:TypeArguments="x:String" Expression="o:Order"><WriteLine x:Key="o:Order" /></Switch>""")]
    [InlineData("""<ui:InvokeWorkflowFile><ui:InvokeWorkflowFile.Arguments><InArgument x:TypeArguments="x:Int32" x:Key="o:Order">1</InArgument></ui:InvokeWorkflowFile.Arguments></ui:InvokeWorkflowFile>""")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><scg:Dictionary x:TypeArguments="x:String, x:Object"><x:Int32 x:Key="o:Order">1</x:Int32></scg:Dictionary></ui:Custom.Kind></ui:Custom>""")]
    [InlineData("""<x:Members><x:Property Name="in_Kind" Type="InArgument(x:String)" /></x:Members><this:Main.in_Kind>o:Order</this:Main.in_Kind>""")]
    [InlineData("""<x:Members><x:Property Name="in_Kind" Type="x:String" /></x:Members><this:Main.in_Kind>o:Order</this:Main.in_Kind>""")]
    // Here the type of the property decides what the text means.
    [InlineData("""<ui:Custom Kind="o:Order" />""", "Kind namespace")]
    [InlineData("""<WriteLine ui:Custom.Kind="o:Order" />""", "Custom.Kind namespace")]
    [InlineData("""<WriteLine Text="{o:Order Kind=}" />""", "Text namespace")]
    [InlineData("""<Assign Value="o:Order" x:TypeArguments="x:Object" To="[a]" />""", "Value namespace")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><InArgument x:TypeArguments="x:Object">o:Order</InArgument></ui:Custom.Kind></ui:Custom>""", "Kind namespace")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><Literal x:TypeArguments="sys:Type" Value="o:Order" /></ui:Custom.Kind></ui:Custom>""", "Kind namespace")]
    [InlineData("""<Switch x:TypeArguments="sys:Type"><WriteLine x:Key="o:Order" /></Switch>""", "Key namespace")]
    [InlineData("""<ui:Custom><ui:Custom.Kind><scg:Dictionary x:TypeArguments="sys:Type, x:String"><x:String x:Key="o:Order">1</x:String></scg:Dictionary></ui:Custom.Kind></ui:Custom>""", "Kind.content[\"o:Order\"] key namespace")]
    [InlineData("""<x:Members><x:Property Name="in_Kind" Type="InArgument(x:Object)" /></x:Members><this:Main.in_Kind>o:Order</this:Main.in_Kind>""", "Default namespace")]
    public void APrefixInAStringIsOnlyText(string content, string? expected = null)
    {
        string With(string library) => Header.Replace("x:Class", $"xmlns:this=\"clr-namespace:\" xmlns:sys=\"clr-namespace:System;assembly=mscorlib\" xmlns:scg=\"clr-namespace:System.Collections.Generic;assembly=mscorlib\" xmlns:o=\"clr-namespace:Orders;assembly={library}\" x:Class") + content + "</Activity>";
        var changes = Diff(With("A"), With("B"));
        if (expected == null) Assert.Empty(changes);
        else Assert.Equal(expected, Assert.Single(Assert.Single(changes).Properties).Name);
    }

    // One version can have the value as an attribute, which does not say its type.
    [Fact]
    public void AnElementSaysThatTheAttributeIsAString()
    {
        static string With(string library, string activity) => Header.Replace("x:Class", $"xmlns:o=\"clr-namespace:Orders;assembly={library}\" x:Class") + activity + "</Activity>";
        const string attribute = """<ui:Custom Kind="o:Order" />""", element = """<ui:Custom><ui:Custom.Kind><InArgument x:TypeArguments="x:String">o:Order</InArgument></ui:Custom.Kind></ui:Custom>""";
        Assert.Empty(Diff(With("A", attribute), With("B", element)));
        Assert.Empty(Diff(With("A", element), With("B", attribute)));
        Assert.NotEmpty(Diff(With("A", attribute), With("B", element.Replace("x:String", "x:Object"))));
    }

    // Such a text can name types of .NET, which have several assemblies.
    [Theory]
    [InlineData("o:DataTable", "System.Data", "System.Data", "System.Data.Common", false)]
    [InlineData("o:Version", "System", "mscorlib", "System.Private.CoreLib", false)]
    [InlineData("x:Func(o:Int32, o:Environment+SpecialFolder)", "System", "mscorlib", "System.Runtime", false)]
    // One of the names is no such type, or only one assembly has it.
    [InlineData("o:DataTable, o:Order", "System.Data", "System.Data", "System.Data.Common", true)]
    [InlineData("o:Order, o:DataTable", "System.Data", "System.Data", "System.Data.Common", true)]
    [InlineData("o:DataTable", "System.Data", "System.Data", "System.Xml", true)]
    public void APrefixForAnotherAssemblyOfTheSameTypeIsNoChange(string text, string space, string before, string after, bool differs)
    {
        string With(string assembly) => Header.Replace("x:Class", $"xmlns:o=\"clr-namespace:{space};assembly={assembly}\" x:Class") + $"""<Sequence><ui:Custom DisplayName="Custom" Kind="{text}" /></Sequence></Activity>""";
        var changes = Diff(With(before), With(after));
        Assert.Equal(differs, changes.Count == 1);
        if (differs) Assert.Equal("Kind namespace", Assert.Single(changes[0].Properties).Name);
    }

    // Only the type of a property says whether a prefix or white space means something.
    [Fact]
    public void AnOrdinaryTextIsComparedAsItIs()
    {
        const string prefix = """xmlns:s1="clr-namespace:System;assembly=mscorlib" xmlns:s2="clr-namespace:System;assembly=mscorlib" """;
        static string With(string activity) => Header.Replace("x:Class", prefix + "x:Class") + activity + "</Activity>";
        static string Text(string text) => With($"""<WriteLine Text="{text}" />""");
        foreach (var (before, after) in new[] { ("s1:String", "s2:String"), ("[ a ]", "[a]"), (" [a] ", "[a]"), ("%[a]", "[a]"), ("a", "a "), ("{}{x:Null}", "{x:Null}"), ("{x:Null}", "{x:Null} "), ("{x:Null}", " {x:Null}") })
            Assert.Equal("Text", Assert.Single(Assert.Single(Diff(Text(before), Text(after))).Properties).Name);
        // The braces only escape markup.
        Assert.Empty(Diff(Text("{}[a]"), Text("[a]")));
        Assert.Empty(Diff(Text("{}a"), Text("a")));

        // These hold types.
        static string Method(string type) => With($"""<InvokeMethod MethodName="Collect" TargetType="{type}" />""");
        Assert.Empty(Diff(Method("s1:GC"), Method("s2:GC")));
        Assert.NotEmpty(Diff(Method("s1:GC"), Method("s2:Math")));
        static string Custom(string attribute, string element = "") => With($"""<Sequence><ui:Custom DisplayName="Custom" {attribute}>{element}</ui:Custom></Sequence>""");
        Assert.Empty(Diff(Custom("""Kind="{x:Type s1:Version}" """), Custom("", """<ui:Custom.Kind><x:Type TypeName="s2:Version" /></ui:Custom.Kind>""")));
        Assert.Empty(Diff(Custom("""Kind="{x:Type s1:Version}" """), Custom("", """<ui:Custom.Kind><x:Type Type="s2:Version" /></ui:Custom.Kind>""")));
        Assert.NotEmpty(Diff(Custom("""Kind="{x:Type s1:Version}" """), Custom("", """<ui:Custom.Kind><x:Type TypeName="s2:Uri" /></ui:Custom.Kind>""")));
    }

    [Theory]
    // The same type from another assembly name of the core library, and the alias of x:.
    [InlineData("s1:String", "x:String", false)]
    [InlineData("s1:Version", "s2:Version", false)]
    // The same short name in another library.
    [InlineData("s1:Version", "s3:Version", true)]
    [InlineData("s4:List(x:String)", "s4:List(x:Int32)", true)]
    [InlineData("s1:String[]", "s2:String [ ]", false)]
    [InlineData("s4:List(s1:String[])[]", "s4:List( s2:String[] )[]", false)]
    [InlineData("s1:String[]", "s1:String[,]", true)]
    // A file with one of these does not load.
    [InlineData("s1:String[]", "x:String[]", true)]
    [InlineData("s4:List(s1:Int32[])", "s4:List(x:Int32[])", true)]
    [InlineData("s3:Order", "s3:1Order", true)]
    [InlineData("Order", ":Order", true)]
    [InlineData("s3:Order+Line", "s3:Order+Line ", true)]
    public void TypesAreComparedWithTheirNamespaces(string before, string after, bool differs)
    {
        string With(string type) => Header.Replace("x:Class", """xmlns:s1="clr-namespace:System;assembly=mscorlib" xmlns:s2="clr-namespace:System;assembly=System.Private.CoreLib" xmlns:s3="clr-namespace:Contoso;assembly=Contoso" xmlns:s4="clr-namespace:System.Collections.Generic;assembly=mscorlib" x:Class""")
            + $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="{type}" Name="v" /></Sequence.Variables></Sequence></Activity>""";
        var changes = Diff(With(before), With(after));
        Assert.Equal(differs, changes.Count == 1);
        // A reader must see a difference between two types with the same short name.
        if (after == "s3:Version") Assert.Contains("Contoso", new DiffText(markdown: true).Write(Report([.. changes]), null));
    }

    // Projects for Windows - Legacy and for Windows name another assembly for the same type.
    [Theory]
    [InlineData("System.Data", "DataTable", "System.Data", "System.Data.Common", false)]
    [InlineData("System.Net.Mail", "MailMessage", "System", "System.Net.Mail", false)]
    [InlineData("System.Text.RegularExpressions", "Match", "System", "System.Text.RegularExpressions", false)]
    [InlineData("System.Collections.Generic", "Queue(x:String)", "System", "System.Collections", false)]
    [InlineData("System.Collections.Generic", "Dictionary(x:String, x:Object)", "mscorlib", "System.Collections", false)]
    [InlineData("System", "Environment+SpecialFolder", "mscorlib", "System.Private.CoreLib", false)]
    [InlineData("System", "Version", "netstandard", "SYSTEM.RUNTIME", false)]
    // Neither of the two leads to the type, or only one does. The file does not load then.
    [InlineData("System.Data", "DataTable", "System.Data", "System.Xml", true)]
    [InlineData("System.Data", "DataTable", "mscorlib", "System.Runtime", true)]
    [InlineData("System.Data", "Order", "System.Data", "System.Data.Common", true)]
    [InlineData("System.Data", "DataTable", "System.Data", "../System.Data", true)]
    [InlineData("Contoso", "Order", "Contoso", "Contoso.Orders", true)]
    public void AnAssemblyThatLeadsToTheTypeIsNoChange(string space, string type, string before, string after, bool differs)
    {
        string With(string assembly) => Header.Replace("x:Class", $"xmlns:t=\"clr-namespace:{space};assembly={assembly}\" x:Class")
            + $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="t:{type}" Name="v" /></Sequence.Variables></Sequence></Activity>""";
        Assert.Equal(differs, Diff(With(before), With(after)).Count == 1);
        // A constant or a value of an enumeration belongs to its type.
        if (type.Contains('(')) return;
        string Kind(string assembly, string member) => Header.Replace("x:Class", $"xmlns:t=\"clr-namespace:{space};assembly={assembly}\" x:Class")
            + $$"""<Sequence><ui:Custom DisplayName="Custom" Kind="{x:Static t:{{type}}.{{member}}}" /></Sequence></Activity>""";
        Assert.Equal(differs, Diff(Kind(before, "One"), Kind(after, "One")).Count == 1);
        Assert.Single(Diff(Kind(before, "One"), Kind(after, "Two")));
    }

    // One edit can change a value and its type, and the value alone does not show both.
    [Theory]
    [InlineData("""<InArgument x:TypeArguments="x:Int32">5</InArgument>""", """<InArgument x:TypeArguments="x:String">6</InArgument>""", "Any", "Any type")]
    [InlineData("""<InArgument x:TypeArguments="x:Int32">5</InArgument>""", """<InArgument x:TypeArguments="x:String">[name]</InArgument>""", "Any", "Any type")]
    [InlineData("<x:Int32>5</x:Int32>", "<x:Double>6</x:Double>", "Any", "Any type")]
    [InlineData("5", "<x:Int32>6</x:Int32>", "Any", "Any type")]
    [InlineData("a:Level.Info", "b:Level.Warn", "Any", "Any namespace")]
    [InlineData("a:Level.Info", "Warn", "Any")]
    [InlineData("a:Level.Info", "a:Level.Warn", "Any")]
    [InlineData("5", "<x:String>6</x:String>", "Any")]
    [InlineData("""<InArgument x:TypeArguments="x:Int32">5</InArgument>""", """<InArgument x:TypeArguments="x:Int32">6</InArgument>""", "Any")]
    public void ANewTypeIsListedNextToANewValue(string before, string after, params string[] names)
    {
        static string With(string value) => Header.Replace("x:Class", """xmlns:a="clr-namespace:A;assembly=A" xmlns:b="clr-namespace:B;assembly=B" x:Class""")
            + $"""<Sequence><ui:Custom DisplayName="Custom"><ui:Custom.Any>{value}</ui:Custom.Any></ui:Custom></Sequence></Activity>""";
        foreach (var (first, second) in new[] { (before, after), (after, before) })
            Assert.Equal(names, Assert.Single(Diff(With(first), With(second))).Properties.Select(property => property.Name));
        // The type of a hidden value is no secret.
        if (names[^1] != "Any type") return;
        string text = new DiffText(markdown: false).Write(Report([.. Diff(With(before).Replace("Custom.Any", "Custom.Password").Replace("5<", "rainy-Tulip-5<"), With(after).Replace("Custom.Any", "Custom.Password"))]), null);
        Assert.Contains("Password type: ", text);
        Assert.DoesNotContain("Tulip", text);
    }

    [Fact]
    public void ALargeWorkflowIsComparedInTime()
    {
        // 20,000 activities, no usable IDs in the first half and the same ID everywhere in the second one.
        static string Large(int shift) => Workflow(Enumerable.Range(0, 200).Select(block => Sequence(block % 2 == 0 ? null : "Sequence_9",
            Enumerable.Range(0, 100).Select(i => Log($"Step {i % 7}", block % 2 == 0 ? null : "LogMessage_9", $"[{block} + {(i + shift) % 100}]")).ToArray())).ToArray());
        var (first, second) = (Large(0), Large(3));
        var watch = Stopwatch.StartNew();
        Assert.NotEmpty(Diff(first, second));
        Assert.Empty(Diff(first, first));

        // 9,000 assignments share a large target.
        string target = $"<ui:Custom><ui:Settings x:Name=\"Big\">{string.Concat(Enumerable.Range(0, 990).Select(i => $"<ui:Part A=\"item {i}\" />"))}</ui:Settings></ui:Custom>";
        string Shared(string value) => Workflow([target, .. Enumerable.Range(0, 9000).Select(i => $"<Assign To=\"{{x:Reference Big}}\" Value=\"{value} {i}\" />")]);
        Assert.Equal(9000, Diff(Shared("one"), Shared("two")).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    }

    [Fact]
    public void LimitsStopHostileFiles()
    {
        Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse("<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><a>&x;</a>"));
        Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse(string.Concat(Enumerable.Repeat("<a>", 600)) + string.Concat(Enumerable.Repeat("</a>", 600))));
        Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse("<a>" + string.Concat(Enumerable.Repeat("<b/>", 100_001)) + "</a>"));
        // The deepest file that the limit allows, on a thread with a small stack.
        string deep = Header + string.Concat(Enumerable.Repeat("<Sequence>", 505)) + string.Concat(Enumerable.Repeat("</Sequence>", 505)) + "</Activity>";
        string steps = Header + "<Flowchart>" + string.Concat(Enumerable.Repeat("<FlowStep><FlowStep.Next>", 250)) + "<FlowStep />" + string.Concat(Enumerable.Repeat("</FlowStep.Next></FlowStep>", 250)) + "</Flowchart></Activity>";
        string settings = Header + "<Sequence><ui:Custom>" + string.Concat(Enumerable.Repeat("<ui:Settings.A><ui:Settings>", 250)) + "<Sequence />" + string.Concat(Enumerable.Repeat("</ui:Settings></ui:Settings.A>", 250)) + "</ui:Custom></Sequence></Activity>";
        string type = Header + $"""<Sequence x:TypeArguments="{string.Concat(Enumerable.Repeat("x:List(", 100_000))}" /></Activity>""";
        string markup = deep.Replace("<Sequence></Sequence>", $"<ui:Custom Label=\"{string.Concat(Enumerable.Repeat("{ui:Text '", 1))}{string.Concat(Enumerable.Repeat("{ui:Text Key=", 31))}a{new string('}', 31)}'}}\" />");
        // A name in the file is short, and its namespace is long.
        string space = new('n', 1_900), Name = string.Join(", ", Enumerable.Repeat("o:T", 1_900));
        Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse(Header.Replace("x:Class", $"xmlns:o=\"clr-namespace:{space}\" x:Class") + "<Sequence>" + string.Concat(Enumerable.Repeat($"<Sequence x:TypeArguments=\"{Name}\" />", 40)) + "</Sequence></Activity>"));
        Assert.Throws<InvalidDataException>(() => WorkflowTree.Parse($"<a xmlns=\"{space}{space}\" />"));
        int count = 0;
        var thread = new Thread(() =>
        {
            foreach (string text in new[] { deep, steps, settings, type, markup })
            {
                Assert.Empty(Diff(text, text));
                Assert.NotEmpty(new Digest([], [new("Main.xaml", WorkflowTree.Parse(text), null)]).Write(4000));
                count++;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(5, count);
    }

    private static string Source(XamlValue? value) => Assert.IsType<XamlText>(value).Source;
    private static DiffReport Report(params ItemChange[] changes) => new("a", "b", [new(FileKind.Workflow, FileStatus.Changed, "Main.xaml", null, null, changes)], [], []);
    private static List<ItemChange> Diff(string before, string after) => WorkflowDiff.Compare(WorkflowTree.Parse(before), WorkflowTree.Parse(after));
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Data", "Review", name);
    private static string[] Corpus() => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "corpus"), "*.xaml", SearchOption.AllDirectories);

    private static void AssertSame(string before, string after, string name)
    {
        var changes = Diff(before, after);
        Assert.True(changes.Count == 0, name + "\n" + (changes.Count == 0 ? "" : new DiffText(markdown: false).Write(Report([.. changes]), 4000)));
    }
}
