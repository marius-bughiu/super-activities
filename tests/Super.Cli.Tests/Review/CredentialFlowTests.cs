using System.Diagnostics;
using Super.Cli.Review;
using Super.Cli.Xaml;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

/// <summary>A property such as Password can take its value from another place of the file. Nothing there says what the value is.</summary>
public sealed class CredentialFlowTests : IDisposable
{
    private const string First = "Kx7!rainy-Tulip", Second = "Zq4!sunny-Tulip";
    private const string Shared = """<InArgument x:TypeArguments="x:String" x:Name="shared">{0}</InArgument>""", Use = """<ui:Login DisplayName="Use" Password="{x:Reference shared}" />""";
    private const string Kennwort = """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="kennwort" /></Sequence.Variables>""";
    private readonly ReviewFixture _folder = new();

    private static string Workflow(string content, string attributes = "") => $"""
        <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ui="http://schemas.uipath.com/workflow/activities"
          xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib" xmlns:this="clr-namespace:" {attributes}>{content}</Activity>
        """;
    private static string Steps(string steps) => $"""<Sequence DisplayName="Root">{steps}</Sequence>""";
    private static string Holder(string value) => $"""<ui:Custom DisplayName="Holder"><ui:Custom.Other>{value}</ui:Custom.Other></ui:Custom>""";
    private static string Assign(string to, string value) => $"""
        <Assign><Assign.To><OutArgument x:TypeArguments="x:String">{to}</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">{value}</InArgument></Assign.Value></Assign>
        """;

    // The file can define the object before or behind its use, in the same activity or in another one.
    [Theory]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other><ui:Custom.Password><x:Reference>shared</x:Reference></ui:Custom.Password></ui:Custom>""")]
    [InlineData("""<ui:Custom Password="{x:Reference shared}"><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom><ui:Login Password="{x:Reference shared}" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><x:Reference Name="shared" /></ui:Login.Password></ui:Login><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Invoke><ui:Invoke.Arguments><x:Reference x:Key="in_Password">shared</x:Reference></ui:Invoke.Arguments></ui:Invoke><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Login><ui:Login.Password><ui:Decoded Source="{x:Reference shared}" /></ui:Login.Password></ui:Login><ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom>""")]
    [InlineData("""<ui:Custom><ui:Custom.Other>{shared}</ui:Custom.Other></ui:Custom><Assign><Assign.To><OutArgument x:TypeArguments="x:String">[password]</OutArgument></Assign.To><Assign.Value><x:Reference>shared</x:Reference></Assign.Value></Assign>""")]
    // An object that is the display name of an activity, or the key of an entry.
    [InlineData("""<WriteLine><WriteLine.DisplayName><x:String x:Name="shared">{0}</x:String></WriteLine.DisplayName></WriteLine><ui:Login Password="{x:Reference shared}" />""")]
    [InlineData("""<ui:Custom><ui:Custom.Values><ui:Entry Text="a"><x:Key><x:String x:Name="shared">{0}</x:String></x:Key></ui:Entry></ui:Custom.Values></ui:Custom><ui:Login Password="{x:Reference shared}" />""")]
    public async Task AnObjectThatAPasswordRefersToIsHidden(string steps)
    {
        foreach (string shared in (string[])[Shared, """<x:String x:Name="shared">{0}</x:String>""", """<Literal x:TypeArguments="x:String" x:Name="shared" Value="{0}" />""",
            """<CSharpValue x:TypeArguments="x:String" x:Name="shared">"{0}" + suffix</CSharpValue>""", """<ui:Settings x:Name="shared" Content="{0}" />""",
            """<scg:List x:TypeArguments="x:String" x:Name="shared"><x:String>{0}</x:String></scg:List>"""])
            await HiddenAsync(Workflow(Steps(steps.Replace("{shared}", shared))));
    }

    [Theory]
    // An activity inside the object, which has a place of its own in the outline.
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Body><ui:Read DisplayName="Inner" Content="{0}" /></ui:Settings.Body></ui:Settings>""")]
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Body><ui:Read x:Name="inner" DisplayName="Inner" Content="{0}" /></ui:Settings.Body></ui:Settings>""")]
    // The object refers to the next one, also from an inner one or in a circle.
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Next><ui:Settings x:Name="inner"><ui:Settings.Next><x:Reference>third</x:Reference></ui:Settings.Next></ui:Settings></ui:Settings.Next></ui:Settings><ui:Settings x:Name="third" Content="{0}" />""")]
    [InlineData("""<ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>second</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="second"><ui:Settings.Next><x:Reference>third</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="third" Content="{0}" />""")]
    [InlineData("""<ui:Settings x:Name="second" Content="{0}"><ui:Settings.Next><x:Reference>shared</x:Reference></ui:Settings.Next></ui:Settings><ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>second</x:Reference></ui:Settings.Next></ui:Settings>""")]
    [InlineData("""<ui:Settings x:Name="outer"><ui:Settings.Next><ui:Settings x:Name="shared"><ui:Settings.Next><x:Reference>outer</x:Reference></ui:Settings.Next></ui:Settings></ui:Settings.Next><ui:Settings.Content>{0}</ui:Settings.Content></ui:Settings>""")]
    public Task EverythingBehindTheObjectIsHidden(string objects) => HiddenAsync(Workflow(Steps(Holder(objects) + Use)));

    [Theory]
    [InlineData("""<ui:Login Password="[kennwort]" />""")]
    [InlineData("""<ui:Login Password="[KENNWORT.Trim]" />""")]
    [InlineData("""<ui:Login Password="[New NetworkCredential(&quot;bob&quot;, kennwort).Password]" />""")]
    [InlineData("""<ui:Login Password="[kennwort.Split(&quot;,&quot;)(0)]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">kennwort + suffix</CSharpValue></InArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login><ui:Login.Password><OutArgument x:TypeArguments="x:String">[kennwort]</OutArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Invoke><ui:Invoke.Arguments><InArgument x:TypeArguments="x:String" x:Key="in_Password">[kennwort]</InArgument></ui:Invoke.Arguments></ui:Invoke>""")]
    // Over another variable, one step at a time.
    [InlineData("""<Assign><Assign.To><OutArgument x:TypeArguments="x:String">[other]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[kennwort]</InArgument></Assign.Value></Assign><ui:Login Password="[other]" />""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="other" Default="[kennwort]" /></Sequence.Variables><ui:Login Password="[other]" /></Sequence>""")]
    [InlineData("""<Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" Default="[kennwort]" /></Sequence.Variables></Sequence>""")]
    public async Task AVariableThatAPasswordReadsIsHidden(string use)
    {
        const string Declared = """<x:Members><x:Property Name="other" Type="InArgument(x:String)" /></x:Members>""";
        await HiddenAsync(Workflow(Declared + Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + use)));
        await HiddenAsync(Workflow(Declared + Steps(Kennwort + Assign("[kennwort]", "{0}") + use)));
        await HiddenAsync(Workflow(Declared + Steps(Kennwort + Assign("[Kennwort]", "[&quot;{0}&quot; &amp; suffix]") + use)));
        // An argument has its default value at the first element.
        const string argument = """<x:Members><x:Property Name="other" Type="InArgument(x:String)" /><x:Property Name="kennwort" Type="InArgument(x:String)" /></x:Members>""";
        await HiddenAsync(Workflow(argument + Steps(use), "this:Main.kennwort=\"{0}\""));
        await HiddenAsync(Workflow(argument + """<this:Main.kennwort><InArgument x:TypeArguments="x:String"><ui:Text Content="{0}" /></InArgument></this:Main.kennwort>""" + Steps(use)));
        await HiddenAsync(Workflow(argument + "<this:Main.kennwort><x:Reference>shared</x:Reference></this:Main.kennwort>" + Steps(use + Holder(Shared))));
    }

    // Other tools write objects instead of expressions.
    [Theory]
    [InlineData("""<VariableValue x:TypeArguments="x:String" Variable="{x:Reference v}" />""", """<VariableReference x:TypeArguments="x:String" Variable="{x:Reference v}" />""")]
    [InlineData("""<ArgumentValue x:TypeArguments="x:String" ArgumentName="kennwort" />""", """<ArgumentReference x:TypeArguments="x:String" ArgumentName="kennwort" />""")]
    [InlineData("[kennwort]", """<VariableReference x:TypeArguments="x:String" Variable="{x:Reference v}" />""")]
    [InlineData("""<VariableValue x:TypeArguments="x:String" Variable="{x:Reference v}" />""", "[kennwort]")]
    public async Task AVariableBehindAnObjectIsHidden(string read, string write)
    {
        string use = $"""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String">{read}</InArgument></ui:Login.Password></ui:Login>""", named = Kennwort.Replace("<Variable ", "<Variable x:Name=\"v\" ");
        await HiddenAsync(Workflow(Steps(named.Replace("\" />", "\" Default=\"{0}\" />") + use)));
        await HiddenAsync(Workflow(Steps(named + use + Assign(write, "{0}"))));
        await HiddenAsync(Workflow(Steps(named + use + $"""
            <ui:MultipleAssign><ui:MultipleAssign.AssignOperations><ui:AssignOperation><ui:AssignOperation.To><OutArgument x:TypeArguments="x:String">{write}</OutArgument></ui:AssignOperation.To><ui:AssignOperation.Value>{Shared}</ui:AssignOperation.Value></ui:AssignOperation></ui:MultipleAssign.AssignOperations></ui:MultipleAssign>
            """)));
    }

    // Nothing says which entry is the password, so each of them can be.
    [Fact]
    public Task AnyEntryCanBeThePassword() => HiddenAsync(Workflow(Steps(Kennwort + Assign("[kennwort(&quot;first&quot;)]", "{0}") + """<ui:Login Password="[kennwort(name)]" />""")));

    // One edit can remove the use and change the value.
    [Fact]
    public async Task AUseInOneVersionIsEnough()
    {
        string with = Workflow(Steps(Kennwort.Replace("\" />", "\" Default=\"{0}\" />") + Holder(Shared) + Use + """<ui:Login DisplayName="Read" Password="[kennwort]" />""")),
            without = with.Replace("Password=\"[kennwort]\"", "").Replace("Password=\"{x:Reference shared}\"", "");
        string a = _folder.Write("a.xaml", with.Replace("{0}", First)), b = _folder.Write("b.xaml", without.Replace("{0}", Second));
        foreach (string report in (string[])[await DiffAsync(1, a, b), await DiffAsync(1, b, a), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, b, a)).ToString()]) Assert.DoesNotContain("Tulip", report);
        Assert.Contains(Second, await DigestAsync(0, b));
    }

    // A wrong guess must not hide the rest of a workflow.
    [Theory]
    [InlineData("""<ui:Login Password="[data(&quot;DbPassword&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.Item(&quot;Login&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.Rows(0)(&quot;Password&quot;).ToString]" />""")]
    [InlineData("""<ui:Login Password="[data.First()(&quot;Password&quot;).ToString]" />""")]
    [InlineData("""<ui:Login><ui:Login.Password><InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">data["Password"].ToString()</CSharpValue></InArgument></ui:Login.Password></ui:Login>""")]
    [InlineData("""<ui:Login Password="[New String(&quot;x&quot;c, data.Length)]" />""")]
    [InlineData("""<ui:Login Password="data" User="[data]" PasswordLength="[data]" />""")]
    [InlineData("""<ui:Login User="{x:Reference shared}" />""")]
    // The value of a case is a condition, and a reference to a step is a connection.
    [InlineData("""<Switch x:TypeArguments="x:String"><Assign x:Key="Password"><Assign.To><OutArgument x:TypeArguments="x:String">[data]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[data]</InArgument></Assign.Value></Assign></Switch>""")]
    [InlineData("""<Flowchart StartNode="{x:Reference one}"><FlowSwitch x:TypeArguments="x:String" x:Name="one"><FlowStep x:Key="Password" x:Name="two"><Assign><Assign.To><OutArgument x:TypeArguments="x:String">[data]</OutArgument></Assign.To><Assign.Value><InArgument x:TypeArguments="x:String">[data]</InArgument></Assign.Value></Assign></FlowStep><x:Reference x:Key="DbPassword">two</x:Reference></FlowSwitch></Flowchart>""")]
    public async Task OtherValuesStayVisible(string use)
    {
        string file = _folder.Write("Main.xaml", Workflow(Steps("""<Sequence.Variables><Variable x:TypeArguments="x:Object" Name="data" Default="rainy-Tulip" /></Sequence.Variables>""" + Holder(Shared.Replace("{0}", "sunny-Tulip")) + Assign("[data]", "windy-Tulip") + use)));
        string digest = await DigestAsync(0, file);
        foreach (string value in (string[])["rainy-Tulip", "sunny-Tulip", "windy-Tulip"]) Assert.True(digest.Contains(value), digest);
    }

    [Fact]
    public async Task AVariableOfAnotherWorkflowStaysVisible()
    {
        _folder.Write("p/project.json", """{ "name": "p", "main": "One.xaml" }""");
        _folder.Write("p/One.xaml", Workflow(Steps(Kennwort + """<ui:Login Password="[kennwort]" />""" + Assign("[kennwort]", First))));
        _folder.Write("p/Two.xaml", Workflow(Steps(Kennwort + Assign("[kennwort]", Second))));
        string digest = await DigestAsync(0, System.IO.Path.Combine(_folder.Root, "p"));
        Assert.DoesNotContain(First, digest);
        Assert.Contains(Second, digest);
    }

    // The label of a reference stands where the object is used, and a property of a package can hold any value.
    [Fact]
    public async Task AReferenceShowsNoValueOfItsObject()
    {
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps(Holder($"""<ui:Settings x:Name="shared" Name="{First}" />""") + Use + """<ui:Custom User="{x:Reference shared}" />"""))));
        Assert.DoesNotContain("Tulip", digest);
        Assert.Contains("User=-> \"Settings\"", digest);
    }

    [Fact]
    public async Task ATextWithALabelIsNoActivity()
    {
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", Workflow(Steps("""<WriteLine><WriteLine.Text><InArgument x:TypeArguments="x:String" x:Name="a">One</InArgument></WriteLine.Text><WriteLine.DisplayName><x:String x:Name="b">Two</x:String></WriteLine.DisplayName></WriteLine>"""))));
        Assert.Contains("Main.xaml: 2 activities", digest);
        Assert.Contains("WriteLine @2 Text.Expression=One DisplayName.content=Two", digest);
    }

    // Each value leads to the next one, or all of them to the same one. The time must grow with the size of the file only.
    [Fact]
    public void LongChainsAndManyUsesAreFast()
    {
        const int Count = 12_000;
        string chain = string.Concat(Enumerable.Range(0, Count).Select(i => $"""<Assign To="[v{i + 1}]" Value="[v{i}]" />""")), names = string.Join(" &amp; ", Enumerable.Range(0, Count + 1).Select(i => $"v{i}"));
        string variables = "<Sequence.Variables>" + string.Concat(Enumerable.Range(0, Count + 1).Select(i => $"""<Variable x:TypeArguments="x:String" Name="v{i}" Default="{First}{i}" />""")) + "</Sequence.Variables>";
        string objects = string.Concat(Enumerable.Range(0, Count).Select(i => $$"""<ui:Settings x:Name="o{{i}}" Next="{x:Reference o{{i + 1}}}" Content="{{First}}" />"""));
        var time = new Stopwatch();
        foreach (string steps in (string[])[
            variables + chain + $"""<ui:Login Password="[v{Count}]" />""",
            // A target that names all variables, for as many assignments.
            variables + $"""<ui:Custom><ui:Custom.Other><OutArgument x:TypeArguments="x:String" x:Name="all">[{names}]</OutArgument></ui:Custom.Other></ui:Custom>""" + string.Concat(Enumerable.Repeat("""<Assign To="{x:Reference all}" Value="[v1]" />""", Count)) + $"""<ui:Login Password="[{names}]" />""",
            Holder(objects + $"""<ui:Settings x:Name="o{Count}" Content="{First}" />""") + string.Concat(Enumerable.Repeat("""<ui:Login Password="{x:Reference o0}" />""", Count))])
        {
            var tree = WorkflowTree.Parse(Workflow(Steps(steps)));
            time.Start();
            CredentialFlow.Of(tree);
            time.Stop();
            Assert.DoesNotContain("Tulip", new Digest([], [new("Main.xaml", tree, null)]).Write(int.MaxValue));
        }
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(20), $"{time.Elapsed}");
    }

    // content: {0} is the credential.
    private async Task HiddenAsync(string content)
    {
        string a = _folder.Write("a.xaml", content.Replace("{0}", First)), b = _folder.Write("b.xaml", content.Replace("{0}", Second)), none = _folder.Write("none.xaml", Workflow(Steps("")));
        foreach (string report in (string[])[await DiffAsync(1, a, b), await DiffAsync(1, a, b, "--format", "markdown"), (await JsonAsync(1, a, b)).ToString(), await DiffAsync(1, none, a), (await JsonAsync(1, a, none)).ToString(), await DigestAsync(0, a)])
        {
            Assert.True(report.Contains("hidden"), $"{content}\n{report}");
            Assert.False(report.Contains("Tulip"), $"{content}\n{report}");
        }
    }

    public void Dispose() => _folder.Dispose();
}
