using System.Xml.Linq;
using Xunit;

namespace Super.Cli.Tests;

public sealed partial class XamlWorkflowTests
{
    private const string Config = "clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities";
    private const string Load = "<c:LoadConfiguration xmlns:c='" + Config + "' DisplayName='Load &amp; check' />";

    [Theory]
    [InlineData("<Sequence>STEPS</Sequence>")]
    [InlineData("<Sequence><Sequence.Activities>STEPS</Sequence.Activities></Sequence>")]
    [InlineData("<Flowchart StartNode='{x:Reference a}'><FlowStep x:Name='a'><Sequence>STEPS</Sequence></FlowStep></Flowchart>")]
    [InlineData("<StateMachine InitialState='{x:Reference a}'><State x:Name='a'><State.Entry><Sequence>STEPS</Sequence></State.Entry></State></StateMachine>")]
    public void InitializesImmediatelyAfterOneActiveConfigurationLoad(string root)
    {
        string Workflow(string steps) => Project(root.Replace("STEPS", steps));
        const string prefix = "<ui:CommentOut />" + Load + "<!-- retained -->";
        const string tail = "<ui:CommentOut /><WriteLine Text='Process' />";
        string ready = Workflow(prefix + "<ui:CommentOut /><s:SuperInitialize RobotName='Job' />" + tail);
        Assert.True(Read(ready).IsInitialized);
        Assert.Equal(ready, Read(ready).Inject());
        var pending = Read(Workflow(prefix + tail));
        Assert.False(pending.IsInitialized);
        Assert.Equal("System.Activities.Statements.WriteLine", pending.First.Type);
        string result = pending.Inject();
        var added = Assert.Single(XElement.Parse(result).Descendants(Initialize));
        Assert.Equal(XName.Get("LoadConfiguration", Config), added.ElementsBeforeSelf().Last().Name);
        Assert.Contains(prefix, result);
        Assert.Contains(tail, result);
        CheckResult(result);
        CheckResult(Read(Workflow(Load)).Inject());
    }

    [Theory]
    [InlineData("clr-namespace:Super.Config.Activities;assembly=Other")]
    [InlineData("clr-namespace:Super.Config.Activities")]
    [InlineData("clr-namespace:Other;assembly=Super.Config.Activities")]
    public void LookalikeConfigurationLoadersAreOrdinaryWork(string ns)
    {
        var pending = Read(Project($"<Sequence>{Load.Replace(Config, ns)}<s:SuperInitialize /></Sequence>"));
        Assert.False(pending.IsInitialized);
        var result = pending.Inject();
        Assert.Equal(Initialize, XElement.Parse(result).Elements().Single().Elements().First().Name);
        CheckResult(result);
    }

    [Theory]
    [InlineData("<Sequence>LOAD<ui:CommentOut />LOAD<s:SuperInitialize /></Sequence>")]
    [InlineData("<Sequence><WriteLine />LOAD<s:SuperInitialize /></Sequence>")]
    [InlineData("<Sequence><If Condition='True'><If.Then>LOAD</If.Then></If></Sequence>")]
    [InlineData("<Flowchart StartNode='{x:Reference a}'><FlowStep x:Name='a'>LOAD</FlowStep></Flowchart>")]
    [InlineData("<Flowchart><FlowStep><Sequence>LOAD</Sequence></FlowStep></Flowchart>")]
    [InlineData("<StateMachine InitialState='{x:Reference a}'><State x:Name='a'><State.Entry>LOAD</State.Entry></State></StateMachine>")]
    [InlineData("<StateMachine InitialState='{x:Reference a}'><State x:Name='a' Entry='{x:Reference shared}'/><State><State.Entry><Sequence x:Name='shared'>LOAD</Sequence></State.Entry></State></StateMachine>")]
    public void InjectionCannotBypassOrRewriteAmbiguousConfigurationLoads(string root)
    {
        var workflow = Read(Project(root.Replace("LOAD", Load)));
        Assert.False(workflow.IsInitialized);
        var error = Assert.Throws<InvalidDataException>(() => workflow.Inject());
        Assert.Contains("Load Configuration", error.Message);
        Assert.Contains("Super Initialize", error.Message);
    }

    [Fact]
    public void EnabledReferencesToTheLoaderCannotBeMistakenForAnotherEditLocation()
    {
        string loader = Load.Replace("DisplayName=", "x:Name='setup' DisplayName=");
        const string reference = "<x:Reference>setup</x:Reference>";
        var duplicate = Read(Project($"<Sequence>{loader}{reference}</Sequence>"));
        Assert.False(duplicate.IsInitialized);
        Assert.Throws<InvalidDataException>(() => duplicate.Inject());
        var disabled = $"<ui:CommentOut><ui:CommentOut.Body>{reference}</ui:CommentOut.Body></ui:CommentOut>";
        CheckResult(Read(Project($"<Sequence>{loader}{disabled}</Sequence>")).Inject());
    }

    [Fact]
    public void DisabledConfigurationIsIgnoredAndLaterConfiguredInitializationStillRequiresReview()
    {
        string ignored = $"<ui:CommentOut><ui:CommentOut.Body>{Load}</ui:CommentOut.Body></ui:CommentOut>";
        CheckResult(Read(Project($"<Sequence>{ignored}<WriteLine /></Sequence>")).Inject());
        var pending = Read(Project($"<Sequence>{Load}<WriteLine /><s:SuperInitialize RobotName='Test' /></Sequence>"));
        Assert.False(pending.IsInitialized);
        Assert.Contains("settings", Assert.Throws<InvalidDataException>(() => pending.Inject()).Message);
    }
}
