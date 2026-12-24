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
        foreach (string file in new[] { "Data/Review/Framework.xaml", "Data/Review/Flowchart.xaml", "Data/Review/ElseIf.xaml", "workflow-review/after/Main.xaml" })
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
        files = [.. files, Fixture("ElseIf.xaml")];
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            for (int seed = 0; seed < 8; seed++)
            {
                var random = new Random(seed);
                string[] names = [.. XamlRewriter.Names];
                random.Shuffle(names);
                AssertSame(text, new XamlRewriter(random).Rewrite(text, names[..random.Next(2, names.Length)]), $"{file} {seed}");
            }
        }
    }

    // The other direction: whatever a run can notice must appear, also a file that no longer loads after a merge.
    [Fact]
    public async Task EveryChangeThatARunCanNoticeIsReported()
    {
        var files = Corpus().Concat([Fixture("Framework.xaml"), Fixture("Flowchart.xaml"), Fixture("ElseIf.xaml")]);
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
            foreach (int i in Enumerable.Range(0, count).OrderBy(_ => random.Next()).Take(200))
            {
                var copy = XDocument.Parse(text);
                var (name, change) = Mutations(copy).ElementAt(i);
                change();
                var other = WorkflowTree.Parse(copy.ToString(SaveOptions.DisableFormatting));
                if (WorkflowDiff.Compare(tree, other).Count == 0 || WorkflowDiff.Compare(other, tree).Count == 0) hidden.Add($"{Path.GetFileName(item.File)} {(item.Ids ? "" : "without IDs")}: {name}");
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
        foreach (var element in all)
        {
            string name = string.Join('/', element.AncestorsAndSelf().Take(3).Reverse().Select(item => item.Name.LocalName));
            // The list type around the imports is no part of them, and an import can stand there twice.
            bool imports = element.Parent?.Name.LocalName.StartsWith("TextExpression.", StringComparison.Ordinal) == true;
            foreach (var attribute in element.Attributes().ToArray())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.LocalName is "Ignorable" or "Capacity" or "space" || attribute.Name == x + "Name" || imports && attribute.Name == x + "TypeArguments"
                    || layout.Any(layout => attribute.Name.LocalName.EndsWith("." + layout, StringComparison.Ordinal))) continue;
                string label = $"{name}.{attribute.Name.LocalName}", value = attribute.Value;
                yield return (label, () => attribute.Value = value.EndsWith(']') ? value[..^1] + " + 1]" : value.EndsWith(')') ? value[..^1] + "X)" : value + "X");
                if (attribute.Name != x + "Class") yield return (label + " removed", attribute.Remove);
                yield return (label + " as text", () => attribute.Value = "{}" + (value.StartsWith('{') ? value : $"{{{value}}}"));
                // A type name and markup have no white space of their own.
                if (attribute.Name.LocalName is not ("TypeArguments" or "Type") && !value.StartsWith('{')) yield return (label + " with a space", () => attribute.Value = value + " ");
            }
            if (element == document.Root || element.Parent is not { } parent) continue;

            bool property = element.Name.LocalName.Contains('.') || element.Name == x + "Members" || element.Name == x + "Key";
            // The order of steps, arguments, variables and imports has no effect. The list of a flowchart only repeats its steps.
            bool free = imports || parent.Name.LocalName is "Flowchart" or "StateMachine" or "Members" || parent.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal)
                || parent.Parent?.Name.LocalName.StartsWith("TextExpression.", StringComparison.Ordinal) == true;
            bool step = element.Name == x + "Reference" && parent.Name.LocalName is "Flowchart";
            if (!step) yield return (name + " removed", element.Remove);
            if (!imports || property) yield return (name + " renamed", () => element.Name = element.Name.Namespace + (element.Name.LocalName + "X"));
            if (!element.HasElements && element.Value.Length > 0 && !step) yield return (name + " text", () => element.Value += "X");
            if (property) continue;
            yield return (name + " of another library", () => element.Name = XNamespace.Get("clr-namespace:Contoso;assembly=Contoso") + element.Name.LocalName);
            if (!free) yield return (name + " twice", () => element.AddAfterSelf(new XElement(element)));

            var next = element.ElementsAfterSelf().FirstOrDefault(other => !other.Name.LocalName.Contains('.'));
            if (next != null && element.Attribute(x + "Key") is { } key && next.Attribute(x + "Key") is { } other) yield return (name + " key", () => (key.Value, other.Value) = (other.Value, key.Value));
            else if (next != null && !free && element.Element(x + "Key") == null && !XNode.DeepEquals(element, next)) yield return (name + " order", () => { element.Remove(); next.AddAfterSelf(element); });
            if (free || element.Name.LocalName is "InArgument") continue;
            // Into another container, also into another branch of the same activity, or next to a delegate instead of inside.
            foreach (var target in all.Where(target => target != parent && target.HasElements && !target.AncestorsAndSelf().Contains(element) && !target.AncestorsAndSelf().Any(ancestor =>
                ancestor.Name == x + "Members" || ancestor.Name.LocalName.EndsWith(".Variables", StringComparison.Ordinal) || ancestor.Name.LocalName.StartsWith("TextExpression.", StringComparison.Ordinal))).OrderBy(_ => random.Next()).Take(4))
                yield return ($"{name} to {target.Parent?.Name.LocalName}/{target.Name.LocalName}", () => { element.Remove(); target.Add(element); });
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
        // Next to the handler and not inside.
        change = Assert.Single(Diff(Handlers(a, ""), Handlers("", "").Replace("</ui:Custom.Handlers>", a + "</ui:Custom.Handlers>")));
        Assert.Equal((ChangeKind.Moved, "Custom (Handlers[])"), (change.Kind, change.Container[^1]));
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

    // Only the type of a property says whether a prefix or white space means something.
    [Fact]
    public void AnOrdinaryTextIsComparedAsItIs()
    {
        const string prefix = """xmlns:s1="clr-namespace:System;assembly=mscorlib" xmlns:s2="clr-namespace:System;assembly=mscorlib" """;
        static string With(string activity) => Header.Replace("x:Class", prefix + "x:Class") + activity + "</Activity>";
        static string Text(string text) => With($"""<WriteLine Text="{text}" />""");
        foreach (var (before, after) in new[] { ("s1:String", "s2:String"), ("[ a ]", "[a]"), ("a", "a "), ("{}{x:Null}", "{x:Null}"), ("{}[a]", "[a]") })
            Assert.Equal("Text", Assert.Single(Assert.Single(Diff(Text(before), Text(after))).Properties).Name);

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
    public void TypesAreComparedWithTheirNamespaces(string before, string after, bool differs)
    {
        string With(string type) => Header.Replace("x:Class", """xmlns:s1="clr-namespace:System;assembly=mscorlib" xmlns:s2="clr-namespace:System;assembly=System.Private.CoreLib" xmlns:s3="clr-namespace:Contoso;assembly=Contoso" xmlns:s4="clr-namespace:System.Collections.Generic;assembly=mscorlib" x:Class""")
            + $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="{type}" Name="v" /></Sequence.Variables></Sequence></Activity>""";
        var changes = Diff(With(before), With(after));
        Assert.Equal(differs, changes.Count == 1);
        // A reader must see a difference between two types with the same short name.
        if (after.StartsWith("s3")) Assert.Contains("Contoso", new DiffText(markdown: true).Write(Report([.. changes]), null));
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
        int count = 0;
        var thread = new Thread(() =>
        {
            foreach (string text in new[] { deep, steps, settings, type })
            {
                Assert.Empty(Diff(text, text));
                Assert.NotEmpty(new Digest([], [new("Main.xaml", WorkflowTree.Parse(text), null)]).Write(4000));
                count++;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(4, count);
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
