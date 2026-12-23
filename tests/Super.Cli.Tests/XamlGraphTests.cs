using System.Xml.Linq;
using Xunit;

namespace Super.Cli.Tests;

public sealed partial class XamlWorkflowTests
{
    [Theory]
    [InlineData("<Flowchart.StartNode><x:Reference>start</x:Reference></Flowchart.StartNode>")]
    [InlineData("<Flowchart.StartNode><x:Reference Name='start' /></Flowchart.StartNode>")]
    [InlineData("StartNode = '{x:Reference start}'")]
    [InlineData("StartNode=\"{x:Reference Name=start}\"")]
    [InlineData("StartNode=\"{x:Reference Name='start'}\"")]
    [InlineData("StartNode=\"{x:Reference Name = start}\"")]
    [InlineData("StartNode=\"{x:Reference Name = &quot;start&quot;}\"")]
    [InlineData("StartNode=\"{x:Reference 'start'}\"")]
    public void FlowchartInsertsOneStepAndPreservesTheOldStartAndItsBackEdge(string start)
    {
        const string nodes = """
            <FlowStep x:Name='superInitialize1'><s:SuperInitialize /></FlowStep>
            <FlowStep x:Name='start' Next='{x:Reference start}'><WriteLine Text='A &amp; B' /></FlowStep>
            """;
        string graph = start.StartsWith('<')
            ? $"<Flowchart>{start}{nodes}</Flowchart>"
            : $"<Flowchart {start} DisplayName='Root > chart'>{nodes}</Flowchart>";
        var workflow = Read(Project(graph));
        Assert.False(workflow.IsInitialized);
        Assert.Equal("System.Activities.Statements.WriteLine", workflow.First.Type);
        var result = workflow.Inject();
        Assert.Contains(nodes, result);
        var chart = XElement.Parse(result).Elements().Single();
        Assert.Null(chart.Attribute("StartNode"));
        var step = chart.Element(XName.Get("Flowchart.StartNode", Wf))!.Elements().Single();
        Assert.Equal("superInitialize2", (string?)step.Attribute(XName.Get("Name", Xaml)));
        Assert.Equal(Initialize, step.Elements().First().Name);
        var reference = step.Element(XName.Get("FlowStep.Next", Wf))!.Elements().Single();
        Assert.Equal(XName.Get("Reference", Xaml), reference.Name);
        Assert.Equal("start", (string?)reference.Attribute("Name") ?? reference.Value);
        Assert.Equal("superInitialize2", chart.Elements().Last().Value);
        CheckResult(result);
    }

    [Fact]
    public void PrefixedInlineFlowchartPreservesCommentsAndExplicitNodeCollection()
    {
        const string old = "<w:FlowDecision q:Name='choice' Condition='[a > b]' />";
        var workflow = Read($"""
            <w:Flowchart xmlns:w="{Wf}" xmlns:q="{Xaml}">
              <w:Flowchart.StartNode>
                <!-- first branch decision -->
                {old}
              </w:Flowchart.StartNode>
              <w:Flowchart.Nodes><q:Reference>choice</q:Reference></w:Flowchart.Nodes>
            </w:Flowchart>
            """);
        var result = workflow.Inject();
        Assert.Contains("<!-- first branch decision -->", result);
        Assert.Contains($"<w:FlowStep.Next>{old}</w:FlowStep.Next>", result);
        Assert.Contains("<q:Reference>superInitialize1</q:Reference>", result);
        CheckResult(result);
    }

    [Fact]
    public void ReadsQuotedNextStepAndStateReferencesWithoutRewritingTheirMarkup()
    {
        var flow = Project("""
            <Flowchart StartNode="{x:Reference Name = 'empty'}">
              <FlowStep x:Name="empty" Next="{x:Reference Name = &quot;first&quot;}" />
              <FlowStep x:Name="first"><s:SuperInitialize /></FlowStep>
            </Flowchart>
            """);
        CheckResult(flow);

        const string reference = "InitialState=\"{x:Reference Name = 'first'}\"";
        var state = Project($"""
            <StateMachine {reference}>
              <State x:Name="first"><State.Entry><WriteLine /></State.Entry></State>
            </StateMachine>
            """);
        var result = Read(state).Inject();
        Assert.Contains(reference, result);
        CheckResult(result);
    }

    [Fact]
    public void ExplicitNullActionDoesNotHideTheFirstExecutableStep()
    {
        var text = Project("""
            <Flowchart>
              <Flowchart.StartNode>
                <FlowStep x:Name="empty">
                  <FlowStep.Action><x:Null /></FlowStep.Action>
                  <FlowStep.Next>
                    <FlowStep x:Name="next"><s:SuperInitialize RobotName="Test" /></FlowStep>
                  </FlowStep.Next>
                </FlowStep>
              </Flowchart.StartNode>
              <x:Reference>empty</x:Reference>
              <x:Reference>next</x:Reference>
            </Flowchart>
            """);
        CheckResult(text);
    }

    [Theory]
    [InlineData("Action='{x:Reference work}'", "")]
    [InlineData("Action=\"{x:Reference Name = 'work'}\"", "")]
    [InlineData("", "<FlowStep.Action><x:Reference>work</x:Reference></FlowStep.Action>")]
    [InlineData("", "<x:Reference Name='work' />")]
    public void ReferencedActionsCountBeforeTheNextStep(string attribute, string content)
    {
        var text = Project($$"""
            <Flowchart StartNode="{x:Reference start}">
              <FlowStep x:Name="start" Next="{x:Reference next}" {{attribute}}>{{content}}</FlowStep>
              <FlowStep x:Name="next"><s:SuperInitialize /></FlowStep>
              <FlowStep><WriteLine x:Name="work" /></FlowStep>
            </Flowchart>
            """);
        var workflow = Read(text);
        Assert.False(workflow.IsInitialized);
        Assert.Equal("System.Activities.Statements.WriteLine", workflow.First.Type);
        Assert.Equal(4, workflow.First.Line);
        var result = workflow.Inject();
        Assert.Contains("<WriteLine x:Name=\"work\" />", result);
        CheckResult(result);
        CheckResult(text.Replace("WriteLine", "s:SuperInitialize"));
        CheckResult(text.Replace("WriteLine", "ui:CommentOut"));
    }

    [Theory]
    [InlineData("Action='{x:Reference missing}'")]
    [InlineData("Action='{x:Reference work}'")]
    [InlineData("Action='{other}'")]
    [InlineData("Action='{x:Null}'", "<WriteLine />")]
    public void UnresolvedOrConflictingActionsCannotBeTreatedAsEmpty(string action, string content = "")
    {
        var text = Project($$"""
            <Flowchart StartNode="{x:Reference start}">
              <FlowStep x:Name="start" Next="{x:Reference next}" {{action}}>{{content}}</FlowStep>
              <FlowStep x:Name="next"><s:SuperInitialize /></FlowStep>
              <FlowStep><WriteLine x:Name="work" /></FlowStep>
              <FlowStep><s:SuperInitialize x:Name="work" /></FlowStep>
            </Flowchart>
            """);
        Assert.Throws<InvalidDataException>(() => Read(text));
    }

    [Fact]
    public void NullActionAttributeAndReferencedStateEntryAndSequenceRespectPlacement()
    {
        CheckResult(Project("""
            <Flowchart StartNode="{x:Reference a}">
              <FlowStep x:Name="a" Action="{x:Null}" Next="{x:Reference b}" />
              <FlowStep x:Name="b"><s:SuperInitialize /></FlowStep>
            </Flowchart>
            """));
        var state = Project("""
            <StateMachine InitialState="{x:Reference first}">
              <State x:Name="first" Entry="{x:Reference work}" />
              <State><State.Entry><s:SuperInitialize x:Name="work" /></State.Entry></State>
            </StateMachine>
            """);
        CheckResult(state);
        Assert.Throws<InvalidDataException>(() => Read(state.Replace("s:SuperInitialize", "WriteLine")).Inject());
        CheckResult(Project("<Sequence><x:Reference>work</x:Reference><s:SuperInitialize x:Name='work' /></Sequence>"));
    }

    [Theory]
    [InlineData("<w:Sequence><w:WriteLine /></w:Sequence>")]
    [InlineData("<w:Flowchart StartNode='{x:Reference a}'><w:FlowStep x:Name='a'><w:WriteLine /></w:FlowStep></w:Flowchart>")]
    [InlineData("<w:StateMachine InitialState='{x:Reference a}'><w:State x:Name='a'><w:State.Entry><w:WriteLine /></w:State.Entry></w:State></w:StateMachine>")]
    public void ClrStatementAliasesPreserveTheOriginalGraphNamespace(string root)
    {
        const string wf = "clr-namespace:System.Activities.Statements;assembly=System.Activities";
        var text = Project(root).Replace("<Activity ", $"<Activity xmlns:w='{wf}' ");
        var workflow = Read(text);
        Assert.False(workflow.IsInitialized);
        Assert.Equal("System.Activities.Statements.WriteLine", workflow.First.Type);
        Assert.Contains(workflow.First, workflow.Activities);
        var injected = workflow.Inject();
        CheckResult(injected);
        Assert.Contains("<w:WriteLine />", injected);
        Assert.DoesNotContain(XElement.Parse(injected).Descendants(), child => child.Name.NamespaceName == Wf);
    }

    [Theory]
    [InlineData("System.Activities.Statements", "System.Activities", "WriteLine")]
    [InlineData("Microsoft.Tools.Activities", "Tools", "ProcessItem")]
    [InlineData("System.Custom.Activities", "Tools", "ProcessItem")]
    public void ClrMappedActionIsExecutableEvenWithoutADesignerId(string ns, string assembly, string type)
    {
        var text = Project($$"""
            <Flowchart xmlns:custom="clr-namespace:{{ns}};assembly={{assembly}}" StartNode="{x:Reference start}">
              <FlowStep x:Name="start" Action="{x:Reference work}" Next="{x:Reference next}" />
              <FlowStep x:Name="next"><s:SuperInitialize /></FlowStep>
              <FlowStep><custom:{{type}} x:Name="work" /></FlowStep>
            </Flowchart>
            """);
        var workflow = Read(text);
        Assert.False(workflow.IsInitialized);
        Assert.Equal(new ActivityLocation("Main.xaml", 4, null, ns + "." + type), workflow.First);
        Assert.Contains(workflow.First, workflow.Activities);
        CheckResult(workflow.Inject());
    }

    [Fact]
    public void EmptyAndDisabledStepsFollowOnlyTheDeclaredPath()
    {
        var text = Project("""
            <Flowchart>
              <Flowchart.StartNode>
                <FlowStep x:Name="empty" Next="{x:Reference disabled}" />
              </Flowchart.StartNode>
              <FlowStep><WriteLine Text="Unreachable" /></FlowStep>
              <FlowStep x:Name="disabled">
                <FlowStep.Action><ui:CommentOut /></FlowStep.Action>
                <FlowStep.Next><x:Reference>first</x:Reference></FlowStep.Next>
              </FlowStep>
              <FlowStep x:Name="first"><Sequence><s:SuperInitialize /></Sequence></FlowStep>
              <x:Reference>empty</x:Reference>
            </Flowchart>
            """);
        CheckResult(text);
        var cycle = Read(text.Replace(">first</x:Reference>", ">empty</x:Reference>"));
        Assert.False(cycle.IsInitialized);
        CheckResult(cycle.Inject());
    }

    [Theory]
    [InlineData("")]
    [InlineData("<State.Entry />")]
    [InlineData("<State.Entry><x:Null /></State.Entry>")]
    [InlineData("<State.Entry><WriteLine Text='Do work' /></State.Entry>")]
    [InlineData("<State.Entry><Sequence><WriteLine Text='Do work' /></Sequence></State.Entry>")]
    public void EditsOnlyTheReferencedInitialStatesEntry(string entry)
    {
        const string other = "<State x:Name='end'><State.Entry><s:SuperInitialize /></State.Entry></State>";
        const string transitions = "<State.Transitions><!-- keep transitions --></State.Transitions>";
        var workflow = Read(Project($"""
            <StateMachine>
              <StateMachine.InitialState><x:Reference>begin</x:Reference></StateMachine.InitialState>
              {other}
              <State x:Name='begin'>{entry}{transitions}</State>
            </StateMachine>
            """));
        Assert.False(workflow.IsInitialized);
        Assert.Contains(workflow.First, workflow.Activities);
        var result = workflow.Inject();
        Assert.Contains(other, result);
        Assert.Contains(transitions, result);
        var initial = XElement.Parse(result).Descendants(XName.Get("State", Wf)).Last();
        var contents = Assert.Single(initial.Elements(XName.Get("State.Entry", Wf)));
        Assert.Single(contents.Descendants(Initialize));
        if (entry.Contains("WriteLine"))
        {
            Assert.Single(contents.Descendants(XName.Get("Sequence", Wf)));
            Assert.Contains("<WriteLine Text='Do work' />", result);
        }
        CheckResult(result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Entry='{x:Null}'")]
    public void InitialStateAttributeResolvesEvenWhenTheStateIsSelfClosing(string entry)
    {
        var text = Project($$"""
            <StateMachine InitialState="{x:Reference first}">
              <State x:Name="first" {{entry}} DisplayName="A > B" />
            </StateMachine>
            """);
        var result = Read(text).Inject();
        Assert.Contains("InitialState=\"{x:Reference first}\"", result);
        Assert.Contains("<State.Entry><s:SuperInitialize", result);
        Assert.DoesNotContain("Entry=", result);
        CheckResult(result);
    }

    [Fact]
    public void GraphIdsRemainAddressableButOnlyActionsCountForPlacement()
    {
        var workflow = Read(Project($"""
            <Flowchart xmlns:d="{Design}">
              <Flowchart.StartNode>
                <FlowStep x:Name="first" d:WorkflowViewState.IdRef="FlowStep_1">
                  <WriteLine d:WorkflowViewState.IdRef="WriteLine_1" />
                </FlowStep>
              </Flowchart.StartNode>
              <x:Reference>first</x:Reference>
            </Flowchart>
            """));
        Assert.Contains(workflow.Activities, location => location.IdRef == "FlowStep_1" && location.Line == 3);
        Assert.Equal("WriteLine_1", workflow.First.IdRef);
    }

    [Theory]
    [InlineData("<If Condition='True'><If.Then><s:SuperInitialize /></If.Then></If>")]
    [InlineData("<Flowchart><FlowStep><s:SuperInitialize /></FlowStep></Flowchart>")]
    [InlineData("<Flowchart StartNode='{x:Reference missing}'><FlowStep x:Name='other' /></Flowchart>")]
    [InlineData("<Flowchart StartNode=\"{x:Reference Name='a}\"><FlowStep x:Name='a' /></Flowchart>")]
    [InlineData("<Flowchart StartNode=\"{x:Reference Other = a}\"><FlowStep x:Name='a' /></Flowchart>")]
    [InlineData("<Flowchart StartNode=\"{x:Reference Name='a', Name='b'}\"><FlowStep x:Name='a' /></Flowchart>")]
    [InlineData("<Flowchart StartNode='{x:Reference a}'><FlowStep x:Name='a' /><FlowStep x:Name='a' /></Flowchart>")]
    [InlineData("<StateMachine><State><State.Entry><s:SuperInitialize /></State.Entry></State></StateMachine>")]
    [InlineData("<StateMachine InitialState='{x:Reference missing}'><State x:Name='other' /></StateMachine>")]
    public void AmbiguousGraphsAndUnsupportedRootsAreNeverRewritten(string document)
    {
        var workflow = Read(Project(document));
        Assert.False(workflow.IsInitialized);
        Assert.Throws<InvalidDataException>(() => workflow.Inject());
    }
}
