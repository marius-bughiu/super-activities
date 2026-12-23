using System.Xml.Linq;
using Xunit;

namespace Super.Cli.Tests;

public sealed partial class XamlWorkflowTests
{
    private const string Wf = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
    private const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Core = "http://schemas.uipath.com/workflow/activities";
    private const string Design = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
    private const string Library = "clr-namespace:Super.Extensions;assembly=Super.Extensions";
    private static readonly XName Initialize = XName.Get("SuperInitialize", Library);
    private static readonly XName IdRef = XName.Get("WorkflowViewState.IdRef", Design);

    [Theory]
    [InlineData("First", true)]
    [InlineData("Late", false)]
    [InlineData("Branch", false)]
    [InlineData("Disabled", false)]
    [InlineData("DisabledThenFirst", true)]
    [InlineData("Lookalike", false)]
    [InlineData("FlowStart", true)]
    [InlineData("FlowDisconnected", false)]
    [InlineData("MachineEntry", true)]
    [InlineData("MachineLate", false)]
    public void StudioAnalyzerFixturesHaveTheSamePlacementAndRoundTrip(string name, bool initialized)
    {
        string file = name + ".xaml";
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AnalyzerFixtures", file));
        var workflow = XamlWorkflow.Parse(file, text);
        Assert.Equal(initialized, workflow.IsInitialized);
        Assert.Equal(file, workflow.First.File);
        Assert.Contains(workflow.First, workflow.Activities);
        var result = workflow.Inject();
        if (initialized) Assert.Equal(text, result);
        else Assert.NotEqual(text, result);
        CheckResult(result);
    }

    [Fact]
    public void DesignerIdPropertiesMapTheirOwnersIncludingTheWrapperAndGraphNodes()
    {
        var workflow = Read($"""
            <Activity x:Class="Main" xmlns="{Wf}" xmlns:x="{Xaml}" xmlns:d="{Design}">
              <d:WorkflowViewState.IdRef>Main2_1</d:WorkflowViewState.IdRef>
              <StateMachine d:WorkflowViewState.IdRef="StateMachine_1">
                <StateMachine.InitialState>
                  <State x:Name="init">
                    <d:WorkflowViewState.IdRef>State_2</d:WorkflowViewState.IdRef>
                    <State.Entry>
                      <TryCatch>
                        <d:WorkflowViewState.IdRef>TryCatch_2</d:WorkflowViewState.IdRef>
                      </TryCatch>
                    </State.Entry>
                  </State>
                </StateMachine.InitialState>
                <x:Reference>init</x:Reference>
              </StateMachine>
              <d:WorkflowViewState.ViewStateManager><d:ViewStateData Id="Main2_1" /></d:WorkflowViewState.ViewStateManager>
            </Activity>
            """);
        Assert.Equal(new[] { "Main2_1", "StateMachine_1", "State_2", "TryCatch_2" },
            workflow.Activities.Select(a => a.IdRef));
        Assert.Equal(new ActivityLocation("Main.xaml", 1, "Main2_1", "System.Activities.Activity"),
            workflow.Activities[0]);
        Assert.Equal(new ActivityLocation("Main.xaml", 8, "TryCatch_2", "System.Activities.Statements.TryCatch"),
            workflow.First);
        CheckResult(workflow.Inject());
    }

    [Fact]
    public void DesignerIdPropertiesReserveIdsWithoutMatchingViewStateData()
    {
        string text = $"""
            <Activity xmlns="{Wf}" xmlns:d="{Design}">
              <d:WorkflowViewState.IdRef>SuperInitialize_1</d:WorkflowViewState.IdRef>
              <Sequence>
                <WriteLine>
                  <d:WorkflowViewState.IdRef> SuperInitialize_2 </d:WorkflowViewState.IdRef>
                </WriteLine>
              </Sequence>
            </Activity>
            """;
        var result = Read(text).Inject();
        Assert.Equal("SuperInitialize_3", Read(result).First.IdRef);
        Assert.Contains("<d:WorkflowViewState.IdRef> SuperInitialize_2 </d:WorkflowViewState.IdRef>", result);
        CheckResult(result);
    }

    [Fact]
    public void SourceMapIncludesDisabledActivitiesButSkipsReferencesPropertiesAndDesignerData()
    {
        var workflow = Read($"""
            <Activity xmlns="{Wf}" xmlns:q="{Xaml}" xmlns:ui="{Core}" xmlns:d="{Design}" xmlns:s="{Library}">
              <q:Members><q:Property Name="In" Type="InArgument(q:String)" /></q:Members>
              <Sequence d:WorkflowViewState.IdRef="Seq_1">
                <Sequence.Variables><Variable q:TypeArguments="q:String" Name="code" /></Sequence.Variables>
                <ui:CommentOut><ui:CommentOut.Body>
                  <s:SuperInitialize d:WorkflowViewState.IdRef="SuperInitialize_1" />
                </ui:CommentOut.Body></ui:CommentOut>
                <WriteLine d:WorkflowViewState.IdRef="WriteLine_5" Text="keep" />
              </Sequence>
              <d:WorkflowViewState.ViewStateManager><d:ViewStateData Id="WriteLine_5" /></d:WorkflowViewState.ViewStateManager>
            </Activity>
            """);
        Assert.False(workflow.IsInitialized);
        Assert.Equal(new ActivityLocation("Main.xaml", 8, "WriteLine_5", "System.Activities.Statements.WriteLine"),
            workflow.First);
        Assert.Equal(new[] { "System.Activities.Statements.Sequence", "UiPath.Core.Activities.CommentOut",
            "Super.Extensions.SuperInitialize", workflow.First.Type }, workflow.Activities.Select(a => a.Type));
    }

    [Fact]
    public void ClrCollectionPropertiesAreNotExecutableActivities()
    {
        var workflow = Read(Project("""
            <Sequence xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib">
              <ui:InvokeWorkflowFile>
                <ui:InvokeWorkflowFile.Arguments>
                  <scg:Dictionary x:TypeArguments="x:String, Argument" />
                </ui:InvokeWorkflowFile.Arguments>
              </ui:InvokeWorkflowFile>
            </Sequence>
            """));
        Assert.Equal(["System.Activities.Statements.Sequence", "UiPath.Core.Activities.InvokeWorkflowFile"],
            workflow.Activities.Select(a => a.Type));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void InsertsOneLineWithoutReserializingTheSource(string newline)
    {
        string text = "\uFEFF" + string.Join(newline, new[]
        {
            "<?xml version='1.0' encoding='utf-8'?>",
            $"<wf:Activity xmlns:wf='{Wf}' xmlns:state='{Design}' xmlns:ext='{Library}'>",
            "\t<wf:Sequence DisplayName='A > B'>",
            "\t\t<wf:Sequence.Variables />",
            "\t\t<wf:Sequence.Activities>",
            "\t\t\t<!-- <WriteLine /> must remain a comment -->",
            "\t\t\t<wf:WriteLine Text='&amp; &quot; > /&gt;' state:WorkflowViewState.IdRef='SuperInitialize_1' />",
            "\t\t</wf:Sequence.Activities>",
            "\t</wf:Sequence>",
            "\t<state:WorkflowViewState.ViewStateManager><state:ViewStateData Id='SuperInitialize_2' /></state:WorkflowViewState.ViewStateManager>",
            "</wf:Activity>", ""
        });
        var before = Read(text);
        Assert.Equal(7, before.First.Line);
        var result = before.Inject();
        var lines = result.Split(newline).ToList();
        Assert.StartsWith("\t\t\t<ext:SuperInitialize ", lines[6]);
        Assert.Contains("state:WorkflowViewState.IdRef=\"SuperInitialize_3\"", lines[6]);
        lines.RemoveAt(6);
        Assert.Equal(text, string.Join(newline, lines));
        CheckResult(result);
    }

    [Fact]
    public void LocalAliasesDoNotShadowTheProjectsExistingPrefixes()
    {
        string text = $"""
            <Activity xmlns="{Wf}" xmlns:super="urn:other" xmlns:sap2010="urn:s" xmlns:mc="urn:m">
              <Sequence xmlns:super1="urn:also-other"><super:Work /></Sequence>
            </Activity>
            """;
        var result = Read(text).Inject();
        var xml = XElement.Parse(result);
        var added = Assert.Single(xml.Descendants(Initialize));
        Assert.Equal("super2", added.GetPrefixOfNamespace(Library));
        Assert.Equal("sap20101", added.GetPrefixOfNamespace(Design));
        Assert.Equal("SuperInitialize_1", (string?)added.Attribute(IdRef));
        Assert.Contains("mc1:Ignorable=\"sap20101\"", result);
        Assert.Contains("<super:Work />", result);
        CheckResult(result);
    }

    [Theory]
    [InlineData("<Sequence />")]
    [InlineData("<Sequence DisplayName='a > b'/>")]
    [InlineData("<Sequence><!-- no steps --></Sequence>")]
    [InlineData("<Sequence><Sequence.Variables /></Sequence>")]
    [InlineData("<Sequence><Sequence.Activities /></Sequence>")]
    [InlineData("<Sequence><ui:CommentOut /></Sequence>")]
    public void EmptySequencesRemainMappableAndAcceptAnInitializer(string body)
    {
        var workflow = Read(Project(body));
        Assert.False(workflow.IsInitialized);
        Assert.Equal("System.Activities.Statements.Sequence", workflow.First.Type);
        Assert.Contains(workflow.First, workflow.Activities);
        CheckResult(workflow.Inject());
    }

    [Theory]
    [InlineData("clr-namespace:Super.Extensions;assembly=Different")]
    [InlineData("clr-namespace:Super.Extensions")]
    [InlineData("clr-namespace:Different;assembly=Super.Extensions")]
    public void LookalikeTypesDoNotSatisfyTheRule(string ns)
    {
        var workflow = Read(Project($"<Sequence><other:SuperInitialize xmlns:other='{ns}' /></Sequence>"));
        Assert.False(workflow.IsInitialized);
        CheckResult(workflow.Inject());
    }

    [Theory]
    [InlineData("<s:SuperInitialize AdditionalEvents='Lifecycle' />")]
    [InlineData("<s:SuperInitialize Configuration='private-setting' />")]
    [InlineData("<s:SuperInitialize><s:SuperInitialize.Credentials>private-setting</s:SuperInitialize.Credentials></s:SuperInitialize>")]
    public void InsertionCannotOverrideAnExistingConfiguredInitializer(string activity)
    {
        var late = Read(Project($"<Sequence><WriteLine />{activity}</Sequence>"));
        var error = Assert.Throws<InvalidDataException>(() => late.Inject());
        Assert.DoesNotContain("private-setting", error.ToString());
        string first = Project($"<Sequence>{activity}</Sequence>");
        Assert.Equal(first, Read(first).Inject());
        var disabled = Read(Project($"<Sequence><ui:CommentOut><ui:CommentOut.Body>{activity}</ui:CommentOut.Body></ui:CommentOut></Sequence>"));
        CheckResult(disabled.Inject());
    }

    [Theory]
    [InlineData("<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///private-setting'>]><a>&x;</a>")]
    [InlineData("<Sequence><private-setting></Sequence>")]
    [InlineData("<Sequence/><private-setting/>")]
    [InlineData("<Activity xmlns='http://schemas.microsoft.com/netfx/2009/xaml/activities'><Sequence/><Sequence/></Activity>")]
    public void XmlErrorsOmitInputAndRejectUnsafeOrAmbiguousDocuments(string text)
    {
        var error = Assert.Throws<InvalidDataException>(() => Read(text));
        Assert.DoesNotContain("private-setting", error.ToString());
    }

    [Fact]
    public void RejectsExcessiveDepthSizeAndElementCount()
    {
        Assert.Throws<InvalidDataException>(() => Read(new string(' ', 16 * 1024 * 1024 + 1)));
        Assert.Throws<InvalidDataException>(() => Read(string.Concat(Enumerable.Repeat("<a>", 513)) +
            string.Concat(Enumerable.Repeat("</a>", 513))));
        Assert.Throws<InvalidDataException>(() => Read("<a>" + string.Concat(Enumerable.Repeat("<b/>", 100_000)) + "</a>"));
    }

    private static XamlWorkflow Read(string text) => XamlWorkflow.Parse("Main.xaml", text);

    private static string Project(string body) =>
        $"<Activity xmlns='{Wf}' xmlns:x='{Xaml}' xmlns:ui='{Core}' xmlns:s='{Library}'>{body}</Activity>";

    private static void CheckResult(string result)
    {
        var workflow = Read(result);
        Assert.True(workflow.IsInitialized);
        Assert.Equal("Super.Extensions.SuperInitialize", workflow.First.Type);
        Assert.Contains(workflow.First, workflow.Activities);
        Assert.Equal(result, workflow.Inject());
    }
}
