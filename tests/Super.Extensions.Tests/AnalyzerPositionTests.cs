using System.Xml.Linq;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.SuperInitializeAnalyzerTests.AnalyzerProxy;

namespace Super.Extensions.Tests;

public sealed class AnalyzerPositionTests
{
    private static readonly XNamespace Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("First.xaml", false)]
    [InlineData("Late.xaml", true)]
    [InlineData("Branch.xaml", true)]
    [InlineData("Disabled.xaml", true)]
    [InlineData("DisabledThenFirst.xaml", false)]
    [InlineData("Lookalike.xaml", true)]
    [InlineData("FlowStart.xaml", false)]
    [InlineData("FlowDisconnected.xaml", true)]
    [InlineData("MachineEntry.xaml", false)]
    [InlineData("MachineLate.xaml", true)]
    public void RequiresInitializationAtTheFirstExecutablePosition(string fixture, bool hasErrors)
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AnalyzerFixtures", fixture));
        var root = Activity(document.Root!.Elements().Single());
        var project = For<IProjectSummary>((name, _) => name switch
        {
            "get_EntryPointName" => "Main.xaml",
            "get_EntryPoints" or "get_TestCases" => Array.Empty<string>(),
            "get_Directory" or "get_ProjectFilePath" => null,
            _ => throw new NotSupportedException(name)
        });
        var workflow = For<IWorkflowModel>((name, _) => name switch
        {
            "get_Project" => project,
            "get_RelativePath" => "Main.xaml",
            "get_Root" => root,
            _ => throw new NotSupportedException(name)
        });
        var rule = new Rule<IWorkflowModel>("Check initialization", "SUPER-001", SuperInitializeAnalyzerRule.Inspect);
        Assert.Equal(hasErrors, SuperInitializeAnalyzerRule.Inspect(workflow, rule).HasErrors);
    }

    // Project only the XAML shapes used here onto the public Studio models. This keeps
    // CommentOut and the lookalike activity independent of installed activity packages.
    private static IActivityModel Activity(XElement element)
    {
        if (element.Name == Wf + "Flowchart")
        {
            var nodes = Members(element).ToDictionary(node => node, FlowStep);
            return For<IFlowchartModel>((name, _) => name switch
            {
                "get_Type" => TypeName(element),
                "get_StartNode" => nodes[Property(element, "StartNode")],
                "get_Nodes" => nodes.Values,
                "get_Children" => nodes.Values.Select(node => node.ChildActivity).ToArray(),
                _ => throw new NotSupportedException(name)
            });
        }
        if (element.Name == Wf + "StateMachine")
        {
            var states = Members(element).ToDictionary(state => state, State);
            return For<IStateMachineModel>((name, _) => name switch
            {
                "get_Type" => TypeName(element),
                "get_InitialState" => states[Property(element, "InitialState")],
                "get_States" => states.Values,
                "get_Children" => states.Values.Select(state => state.Entry).ToArray(),
                _ => throw new NotSupportedException(name)
            });
        }
        var children = element.Elements().Select(child =>
            Activity(child.Name.LocalName.Contains('.') ? child.Elements().Single() : child)).ToArray();
        return For<IActivityModel>((name, _) => name switch
        {
            "get_Type" => TypeName(element),
            "get_Children" => children,
            _ => throw new NotSupportedException(name)
        });
    }

    private static IFlowNodeModel FlowStep(XElement step)
    {
        var child = Activity(step.Elements().Single());
        return For<IFlowNodeModel>((name, _) => name switch
        {
            "get_Type" => TypeName(step),
            "get_ChildActivity" => child,
            "get_OutConnections" => Array.Empty<IConnection>(),
            _ => throw new NotSupportedException(name)
        });
    }

    private static IStateModel State(XElement state)
    {
        var entry = Activity(Property(state, "Entry"));
        return For<IStateModel>((name, _) => name switch
        {
            "get_Entry" => entry,
            _ => throw new NotSupportedException(name)
        });
    }

    // Both graphs list the start object last. Resolve x:Reference to keep collection
    // order independent of the explicit StartNode and InitialState properties.
    private static IEnumerable<XElement> Members(XElement graph) =>
        graph.Elements().Where(e => !e.Name.LocalName.Contains('.')).Select(e =>
            e.Name == Xaml + "Reference"
                ? graph.Descendants().Single(node => (string?)node.Attribute(Xaml + "Name") == e.Value)
                : e);

    private static XElement Property(XElement owner, string name) =>
        owner.Element(Wf + $"{owner.Name.LocalName}.{name}")!.Elements().Single();

    private static string TypeName(XElement element)
    {
        var ns = element.Name.NamespaceName;
        if (ns == Wf.NamespaceName) return $"System.Activities.Statements.{element.Name.LocalName}, System.Activities";
        if (ns == "http://schemas.uipath.com/workflow/activities")
            return $"UiPath.Core.Activities.{element.Name.LocalName}, UiPath.System.Activities";
        var parts = ns["clr-namespace:".Length..].Split(";assembly=");
        return $"{parts[0]}.{element.Name.LocalName}, {parts[1]}";
    }
}
