using System.Diagnostics;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.AnalyzerProxy;

namespace Super.Governance.Activities.Tests;

public sealed class RuleRegistrationTests
{
    private static readonly string Password = Synthetic.Get("password");

    [Fact]
    public void EveryRuleHasTheTextThatStudioShows()
    {
        var rules = RuleRunner.Rules();
        Assert.Equal(15, rules.Count);
        Assert.All(rules, rule =>
        {
            Assert.Contains(rule.DefaultErrorLevel, new[] { TraceLevel.Warning, TraceLevel.Info });
            Assert.False(string.IsNullOrWhiteSpace(rule.Name));
            Assert.False(string.IsNullOrWhiteSpace(rule.RecommendationMessage));
            Assert.All(rule.Parameters, entry =>
            {
                Assert.Equal(entry.Key, entry.Value.Key);
                Assert.False(string.IsNullOrWhiteSpace(entry.Value.LocalizedDisplayName));
                Assert.Null(entry.Value.Value);
                Assert.NotNull(entry.Value.DefaultValue);
            });
            Assert.Contains("Suppressions", rule.Parameters.Keys);
        });
    }

    [Theory]
    [InlineData("Main.xaml", 0)]
    [InlineData("*", 0)]
    [InlineData("main.XAML|review*", 0)]
    [InlineData("Other.xaml", 2)]
    [InlineData("Main.xaml|First", 1)]
    [InlineData("Other.xaml; Main.xaml | First ,Main.xaml|Review: second", 0)]
    [InlineData("Main.xaml|", 2)]
    [InlineData("", 2)]
    [InlineData(null, 2)]
    public void SuppressionsNameAFileOrOneActivity(string? suppressions, int count)
    {
        var workflow = Workflow("""
            <WriteLine DisplayName="First" Text="http://orders.contoso.com" />
            <WriteLine DisplayName="Review: second" Text="http://orders.contoso.com" />
            """);
        if (suppressions == "main.XAML|review*")
            workflow = Workflow("""<WriteLine DisplayName="Review: second" Text="http://orders.contoso.com" />""");
        Assert.Equal(count, Messages("SUPER-SEC-003", workflow, ("Suppressions", suppressions)).Length);
    }

    [Theory]
    [InlineData("orders.contoso.com", 0)]
    [InlineData("*.contoso.com", 0)]
    [InlineData("*.CONTOSO.com, db", 0)]
    [InlineData("contoso.com", 1)]
    [InlineData("orders", 1)]
    public void AllowedHostsExtendTheLocalAddresses(string hosts, int count) => Assert.Equal(count, Messages("SUPER-SEC-003",
        Workflow("""<WriteLine Text="http://orders.contoso.com:8080/api" /><WriteLine Text="http://localhost/api" />"""), ("AllowedHosts", hosts)).Length);

    // A name can start like an address of this machine.
    [Theory]
    [InlineData("127.0.0.1:8080", 0)]
    [InlineData("127.8.9.10", 0)]
    [InlineData("[::1]", 0)]
    [InlineData("[0:0:0:0:0:0:0:1]:8080", 0)]
    [InlineData("orders.localhost", 0)]
    [InlineData("127.orders.contoso.com", 1)]
    [InlineData("127.0.0.1.contoso.com", 1)]
    [InlineData("localhost.contoso.com", 1)]
    [InlineData("10.0.0.1", 1)]
    [InlineData("[2001:db8::1]", 1)]
    public void OnlyThisMachineIsLocal(string host, int count) =>
        Assert.Equal(count, Messages("SUPER-SEC-003", Workflow($"""<WriteLine Text="http://{host}/api" />""")).Length);

    // Only the last @ ends the password. An address that is not valid names no host.
    [Theory]
    [InlineData("http://orders:Tulip@River4821@files.contoso.com/x", "files.contoso.com")]
    [InlineData("http://:Tulip@River4821@files.contoso.com:8080/x", "files.contoso.com")]
    [InlineData("http://files.contoso.com?sender=orders@contoso.com", "files.contoso.com")]
    [InlineData("http://orders@[2001:db8::1]:8080", "[2001:db8::1]")]
    [InlineData("http://orders:Tulip/River4821@files.contoso.com/x", null)]
    [InlineData("http://orders:Tulip-River-4821/x", null)]
    [InlineData("http://orders:Tulip'River4821@files.contoso.com/x", "files.contoso.com")]
    [InlineData("http://orders:Tulip@River4821@files.contoso.com'/x", null)]
    public void AnAddressNamesItsHostAndNeverItsPassword(string address, string? host)
    {
        var workflow = Workflow($"""<ui:HttpClient DisplayName="Export" EndPoint="{address}" />""");
        Assert.Equal([$"\"Export\": Request URL uses http:// without encryption{(host is null ? "" : " for " + host)}."],
            Messages("SUPER-SEC-003", workflow));
        Assert.Equal(host is null ? 1 : 0, Messages("SUPER-SEC-003", workflow, ("AllowedHosts", host ?? "*")).Length);
    }

    // A key of a dictionary helps to find the entry. The argument of a function can be the credential itself.
    [Theory]
    [InlineData("Config(&quot;ApiToken&quot;)", "Config(\"ApiToken\")")]
    [InlineData("row.Item(&quot;User password&quot;)", "row.Item(\"User password\")")]
    [InlineData("Decrypt(&quot;Tulip-River-4821-password&quot;)", "Decrypt(...)")]
    public void ALogNamesTheKeyOfALookupAndNeverACredential(string text, string source) => Assert.Equal(
        [$"\"Record\": Message logs {source} as plain text."],
        Messages("SUPER-SEC-006", Workflow($"""<ui:LogMessage DisplayName="Record" Message="[{text}]" />""")));

    [Fact]
    public void SensitiveNamesReplaceTheDefaults()
    {
        var workflow = Workflow($"""
            <Sequence><Sequence.Variables>
              <Variable x:TypeArguments="x:String" Name="kennwort" Default="{Password}" />
              <Variable x:TypeArguments="x:String" Name="password" Default="{Password}" />
            </Sequence.Variables></Sequence>
            """);
        Assert.Equal(["\"Sequence\": hardcoded password in the default value of password."], Messages("SUPER-SEC-001", workflow));
        Assert.Equal(["\"Sequence\": hardcoded password in the default value of kennwort."],
            Messages("SUPER-SEC-001", workflow, ("SensitiveNames", "Kennwort")));
        Assert.Equal(2, Messages("SUPER-SEC-001", workflow, ("SensitiveNames", "kennwort; password")).Length);
    }

    // One and two letters would match too many names. Without a usable entry the default applies.
    [Theory]
    [InlineData(" , ", "password")]
    [InlineData("pw", "password")]
    [InlineData("pin, id", "cardPin")]
    [InlineData("密码", "数据库密码")]
    public void ShortSensitiveNamesDoNotTurnTheCheckOff(string names, string reported) =>
        Assert.Equal([$"\"Sequence\": hardcoded password in the default value of {reported}."], Messages("SUPER-SEC-001", Workflow($"""
            <Sequence><Sequence.Variables>
              <Variable x:TypeArguments="x:String" Name="cardPin" Default="{Password}" />
              <Variable x:TypeArguments="x:String" Name="orderId" Default="{Password}" />
              <Variable x:TypeArguments="x:String" Name="password" Default="{Password}" />
              <Variable x:TypeArguments="x:String" Name="数据库密码" Default="{Password}" />
            </Sequence.Variables></Sequence>
            """), ("SensitiveNames", names)));

    // Automation Ops stores any text. A value that is not a threshold keeps the default.
    [Theory]
    [InlineData("6", 0)]
    [InlineData("2.5", 1)]
    [InlineData("", 1)]
    [InlineData("0", 1)]
    [InlineData("-1", 1)]
    [InlineData("9", 1)]
    [InlineData("3,5", 1)]
    [InlineData("high", 1)]
    [InlineData("NaN", 1)]
    [InlineData(null, 1)]
    public void EntropyThresholdAcceptsBitsPerCharacter(string? threshold, int count) => Assert.Equal(count,
        Messages("SUPER-SEC-001", Workflow($"""<ui:HttpClient OAuth2Token="{Synthetic.Get("random")}" />"""), ("EntropyThreshold", threshold)).Length);

    [Fact]
    public void AMissingParameterUsesItsDefault()
    {
        var rule = (Rule<IWorkflowModel>)RuleRunner.Rules().Single(rule => rule.Id == "SUPER-SEC-001");
        rule.Parameters.Clear();
        Assert.True(rule.Inspect(Workflow($"""<ui:HttpClient Password="{Password}" />"""), rule).HasErrors);
    }

    // Studio logs the text of an exception that leaves a rule.
    [Fact]
    public void AFailureNamesTheRuleAndHidesTheDetails()
    {
        Assert.All(RuleRunner.Rules(), rule =>
        {
            IInspectionObject model = rule is Rule<IProjectModel>
                ? For<IProjectModel>((_, _) => throw new InvalidOperationException(Password))
                : For<IWorkflowModel>((_, _) => throw new InvalidOperationException(Password));
            // Without these the two package rules have nothing to compare and never read the project.
            (string, string?)[] parameters = rule.Id switch
            {
                "SUPER-SUP-001" => [("ApprovedFeeds", "x")],
                "SUPER-SUP-002" => [("ProductionProjects", "*")],
                _ => []
            };
            var result = RuleRunner.Run(rule.Id, model, parameters);
            Assert.True(result.HasErrors);
            string rest = model is IProjectModel ? "the project files" : "this workflow";
            Assert.Equal([$"{rule.Id} could not finish (InvalidOperationException). Check {rest} yourself."],
                (result.Messages ?? []).Concat((result.InspectionMessages ?? []).Select(message => message.Message)));
        });
        Assert.Throws<OutOfMemoryException>(() =>
            RuleRunner.Run("SUPER-SEC-001", For<IWorkflowModel>((_, _) => throw new OutOfMemoryException())));
    }

    [Fact]
    public void ToleratesAnEmptyModel()
    {
        var project = For<IProjectModel>((_, _) => null);
        var activity = For<IActivityModel>((_, _) => null);
        var empty = For<IWorkflowModel>((member, _) => member == "get_Project" ? project : null);
        var unnamed = For<IWorkflowModel>((member, _) => member == "get_Root" ? activity : null);
        Assert.All(RuleRunner.Rules(), rule =>
        {
            foreach (IInspectionObject model in rule is Rule<IProjectModel> ? new IInspectionObject[] { project } : [empty, unnamed])
                Assert.False(RuleRunner.Run(rule.Id, model).HasErrors);
        });
    }

    [Fact]
    public void HidesACredentialInTheNameOfAnActivityOrVariable()
    {
        string token = Synthetic.Get("github");
        var finding = Assert.Single(RuleRunner.Run("SUPER-SEC-003",
            Workflow($"""<WriteLine DisplayName="Call {token}" Text="http://orders.contoso.com" />""")).InspectionMessages.Cast<ActivityMessage>());
        Assert.Equal("Text uses http:// without encryption for orders.contoso.com.", finding.Message);
        Assert.Null(finding.ActivityDisplayName);
        Assert.False(string.IsNullOrEmpty(finding.ActivityId));
        Assert.NotNull(finding.SourceMember);

        Assert.Equal(["\"Sequence\": A name in this finding looks like a credential and is not shown."], Messages("SUPER-SEC-003", Workflow($"""
            <Sequence><Sequence.Variables>
              <Variable x:TypeArguments="x:String" Name="{token}" Default="http://orders.contoso.com" />
            </Sequence.Variables></Sequence>
            """)));
    }

    [Fact]
    public void ReportsTheSameProblemOncePerActivity() => Assert.Equal(2, Messages("SUPER-SEC-003", Workflow("""
        <WriteLine DisplayName="A" Text="[If(x, &quot;http://a.contoso.com&quot;, If(y, &quot;http://b.contoso.com&quot;, &quot;http://a.contoso.com&quot;))]" />
        """)).Length);

    internal static string[] Messages(string id, IWorkflowModel workflow, params (string, string?)[] parameters) =>
        RuleRunner.Run(id, workflow, parameters).InspectionMessages.Select(message => message.Message).ToArray();

    internal static IWorkflowModel Workflow(string activities, string? folder = null, bool csharp = false, bool annotations = true)
    {
        var document = System.Xml.Linq.XElement.Parse($"""
            <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib"
                xmlns:ui="http://schemas.uipath.com/workflow/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Sequence DisplayName="Main">{activities}</Sequence>
            </Activity>
            """);
        if (folder is not null)
            XamlModel.Save(document, folder, "Main.xaml");
        return new XamlModel(RuleRunner.Project(folder, csharp), annotations: annotations).Workflow(document, "Main.xaml");
    }
}
