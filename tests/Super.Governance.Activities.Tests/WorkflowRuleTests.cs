using System.Security;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;
using Xunit;
using static Super.Extensions.Tests.AnalyzerProxy;
using static Super.Governance.Activities.Tests.RuleRegistrationTests;

namespace Super.Governance.Activities.Tests;

// Cases that a fixture cannot show: project settings, model shapes and special containers.
public sealed class WorkflowRuleTests : IDisposable
{
    private const string Credential = """<ui:GetRobotCredential DisplayName="Get login" AssetName="OrderSystem" />""";
    private static readonly string Password = Synthetic.Get("password");
    private readonly string _folder = Directory.CreateTempSubdirectory("super-governance-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("""{ "targetFramework": "Windows" }""", 1)]
    [InlineData("""{ }""", 1)] // Windows - Legacy
    [InlineData("""{ "targetFramework": "Portable" }""", 0)] // Studio has no Private option here.
    [InlineData("""{ "targetFramework": "Windows", "runtimeOptions": { "excludedLoggedData": ["Get *"] } }""", 0)]
    [InlineData("""{ "targetFramework": "Windows", "runtimeOptions": { "excludedLoggedData": [1, "Private:*"] } }""", 1)]
    [InlineData("""{ "targetFramework": """, 0)]
    [InlineData(null, 0)]
    public void PrivateMarkingDependsOnTheProject(string? manifest, int count)
    {
        if (manifest is not null)
            File.WriteAllText(Path.Combine(_folder, "project.json"), manifest);
        Assert.Equal(count, Count("SUPER-SEC-007", Credential, _folder));
        Assert.Equal(0, Count("SUPER-SEC-007", Credential, folder: null));
    }

    [Theory]
    [InlineData("""<ui:SetCredential Password="{0}" />""", 1)]
    [InlineData("""<ui:HttpClient Password="{0}" OAuth2Token="{0}" />""", 1)]
    [InlineData("""<ui:HttpClient Body="{0}" />""", 0)]
    [InlineData("""<InvokeMethod><InvokeMethod.Parameters><InArgument x:TypeArguments="x:Int32" x:Key="Password">1</InArgument></InvokeMethod.Parameters></InvokeMethod>""", 0)]
    public void SecretRuleReadsTheMembersOfAnyActivity(string activity, int count) =>
        Assert.Equal(count, RuleRunner.Run("SUPER-SEC-001", Workflow(activity.Replace("{0}", Password))).InspectionMessages.Count(message =>
            message.Message.Contains("hardcoded password", StringComparison.Ordinal)));

    // States and transitions hold variables outside of any activity.
    [Fact]
    public void ReadsVariablesOfStates() => Assert.Equal(1, Count("SUPER-SEC-001", $"""
        <StateMachine><State DisplayName="Init"><State.Variables>
          <Variable x:TypeArguments="x:String" Name="password" Default="{Password}" />
        </State.Variables></State></StateMachine>
        """));

    [Fact]
    public void QueryVariablesFollowWhatTheWorkflowStores()
    {
        const string Query = """<ui:ExecuteQuery DisplayName="Query" Sql="[query]" />""";
        const string Variables = """
            <Sequence.Variables><Variable x:TypeArguments="x:String" Name="query" Default="SELECT 1" />
            <Variable x:TypeArguments="x:String" Name="table" Default="Orders" /></Sequence.Variables>
            """;
        static string Assign(string value) => $"""
            <Assign><Assign.To><OutArgument x:TypeArguments="x:String">[query]</OutArgument></Assign.To>
            <Assign.Value><InArgument x:TypeArguments="x:String">[{value}]</InArgument></Assign.Value></Assign>
            """;
        Assert.Equal(0, Count("SUPER-SEC-004", $"<Sequence>{Variables}{Query}</Sequence>"));
        // A constant table name cannot be a parameter. A constant value can.
        Assert.Equal(0, Count("SUPER-SEC-004", $"<Sequence>{Variables}{Assign("\"DELETE FROM \" &amp; table")}{Query}</Sequence>"));
        Assert.Equal(1, Count("SUPER-SEC-004", $"<Sequence>{Variables}{Assign("\"SELECT 1 WHERE Name = '\" &amp; table &amp; \"'\"")}{Query}</Sequence>"));
        Assert.Equal(1, Count("SUPER-SEC-004", $"<Sequence>{Variables}{Assign("\"DELETE FROM \" &amp; in_Table")}{Query}</Sequence>"));
        // Another activity can write to the variable, so its default says nothing.
        Assert.Equal(1, Count("SUPER-SEC-004", $"""
            <Sequence>{Variables}<ui:GetRobotAsset><ui:GetRobotAsset.Value><OutArgument x:TypeArguments="x:String">[table]</OutArgument></ui:GetRobotAsset.Value></ui:GetRobotAsset>
            {Assign("\"DELETE FROM \" &amp; table")}{Query}</Sequence>
            """));
    }

    // Studio writes one entry per parameter or an empty dictionary. A dictionary variable is also possible.
    [Theory]
    [InlineData("""<scg:Dictionary x:TypeArguments="x:String, Argument" />""", 1)]
    [InlineData("""<InArgument x:TypeArguments="x:Object" />""", 1)]
    [InlineData("""<InArgument x:TypeArguments="x:Object">[parameters]</InArgument>""", 0)]
    [InlineData("""<InArgument x:TypeArguments="x:String" x:Key="customer">[customer]</InArgument>""", 0)]
    [InlineData("""<OutArgument x:TypeArguments="x:String" x:Key="total">[total]</OutArgument>""", 0)]
    public void OneParameterSilencesTheQueryRule(string parameters, int count) => Assert.Equal(count, Count("SUPER-SEC-004", $"""
        <ui:ExecuteQuery Sql="[&quot;SELECT 1 WHERE Name = '&quot; &amp; customer &amp; &quot;'&quot;]">
          <ui:ExecuteQuery.Parameters>{parameters}</ui:ExecuteQuery.Parameters>
        </ui:ExecuteQuery>
        """));

    [Fact]
    public void PowerShellInvocationsWithAGenericTypeAreRecognized()
    {
        Assert.Equal(1, Count("SUPER-SEC-005", """<ui:InvokePowerShell x:TypeArguments="x:Object" CommandText="[in_Command]" />"""));
        Assert.Equal(1, Count("SUPER-SEC-005", """<ui:ExecutePowerShell CommandText="[in_Command]" />"""));
        Assert.Equal(0, Count("SUPER-SEC-005", """<ui:StartJob ProcessName="[in_Command]" />"""));
    }

    // The variable has an ordinary name, so only the output tells what it holds.
    [Theory]
    [InlineData("""<ui:RequestCredential Password="[answer]" />""", 1)]
    [InlineData("""<ui:RequestCredential Username="[answer]" />""", 0)]
    [InlineData("""<InvokeMethod><InvokeMethod.Parameters><OutArgument x:TypeArguments="x:String" x:Key="BearerToken">[answer]</OutArgument></InvokeMethod.Parameters></InvokeMethod>""", 1)]
    [InlineData("""<InvokeMethod><InvokeMethod.Parameters><OutArgument x:TypeArguments="x:String" x:Key="NextPageToken">[answer]</OutArgument></InvokeMethod.Parameters></InvokeMethod>""", 0)]
    public void TextOutputsWithACredentialNameAreCredentials(string activity, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-006", $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="answer" /></Sequence.Variables>
            {activity}<ui:LogMessage Message="[answer]" /></Sequence>
            """));

    [Theory]
    [InlineData("Process.Start(command", 1)]
    [InlineData("(Process).Start(command)", 0)]
    [InlineData("job.Start(command)", 0)]
    [InlineData("Process.Start(command.Length.ToString)", 0)]
    public void CommandsInCodeNeedAKnownCall(string code, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-005", $"""<ui:InvokeCode Language="VBNet" Code="{code}" />"""));

    // VB ignores case, so this argument of the code looks like the type Path.
    [Fact]
    public void AnArgumentOfTheCodeCanHaveTheNameOfAType() =>
        Assert.Equal(1, Count("SUPER-SEC-005", """
            <ui:InvokeCode Language="VBNet" Code="Process.Start(path)"><ui:InvokeCode.Arguments>
              <InArgument x:TypeArguments="x:String" x:Key="path">[in_Folder]</InArgument>
            </ui:InvokeCode.Arguments></ui:InvokeCode>
            """));

    // A check of the credential reveals nothing, whatever members and conversions stand between them.
    [Theory]
    [InlineData("password.Trim", 1)]
    [InlineData("password.Substring(0, 2)", 1)]
    [InlineData("CStr(Config(&quot;ApiToken&quot;)).Trim", 1)]
    [InlineData("dt.Rows(0)?(&quot;Password&quot;)", 1)]
    [InlineData("JObject.Parse(body).Item(&quot;access_token&quot;).ToString", 1)]
    [InlineData("If(password.Length &gt; 3, password, &quot;short&quot;)", 1)]
    [InlineData("((New NetworkCredential(&quot;&quot;, login))).Password", 1)]
    [InlineData("password.Trim.Length", 0)]
    [InlineData("If(&quot;&quot; = password.Trim(), &quot;a&quot;, &quot;b&quot;)", 0)]
    [InlineData("If(Trim(password) = &quot;&quot;, &quot;a&quot;, &quot;b&quot;)", 0)]
    [InlineData("If(Convert.ToString(Config(&quot;ApiToken&quot;)) = &quot;&quot;, &quot;a&quot;, &quot;b&quot;)", 0)]
    [InlineData("String.IsNullOrWhiteSpace(CStr(Config(&quot;ApiToken&quot;)))", 0)]
    [InlineData("IsDBNull(row(&quot;Password&quot;))", 0)]
    [InlineData("row.Item(&quot;Password&quot;) Is Nothing", 0)]
    [InlineData("password.Trim.StartsWith(&quot;x&quot;)", 0)]
    [InlineData("NameOf(password)", 0)]
    [InlineData("(New NetworkCredential(&quot;&quot;, login)).Password.Length", 0)]
    // Not a value of the row, and no lookup at all.
    [InlineData("dt.Columns(&quot;Password&quot;).Ordinal", 0)]
    [InlineData("(&quot;Password&quot;)", 0)]
    [InlineData("Wrap(New NetworkCredential(&quot;&quot;, login)).Password", 0)]
    public void LogsOfAValueDifferFromLogsOfACheck(string message, int count) => Assert.Equal(count, Count("SUPER-SEC-006", $"""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" /></Sequence.Variables>
        <ui:LogMessage Message="[{message}]" /></Sequence>
        """));

    // Studio analyzes while people type. An error in one expression would end the check of the workflow.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnfinishedSourceNeverStopsARule(bool csharp)
    {
        string[] parts =
        [
            "(", ")", "{", "}", "[", "]", ".", ",", ";", ":", "=", "+=", "&", "?", "!", "\n", "\"a\"", "\"Password\"", "$\"{", "New", "new", "With", "Dim", "Const", "As", "Of ",
            "Process", "Start", "Shell", "ProcessStartInfo", "StartInfo", "FileName", "Arguments", "NetworkCredential", "Password", "PtrToStringUni",
            "Config", "Item", "ToString", "Trim", "Length", "If", "CType", "Integer", "Parse", "password", "path",
        ];
        var rules = RuleRunner.Rules().OfType<Rule<IWorkflowModel>>().ToArray();
        var random = new Random(68);
        for (int round = 0; round < 500; round++)
        {
            string source = string.Join(random.Next(3) == 0 ? "" : " ", Enumerable.Range(0, random.Next(1, 16)).Select(_ => parts[random.Next(parts.Length)]));
            string text = SecurityElement.Escape(source)!.Replace("\n", "&#xA;", StringComparison.Ordinal);
            string value = csharp ? $"""<CSharpValue x:TypeArguments="x:String">{text}</CSharpValue>""" : $"[{text}]";
            var workflow = Workflow($"""
                <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" /></Sequence.Variables>
                <ui:LogMessage><ui:LogMessage.Message><InArgument x:TypeArguments="x:Object">{value}</InArgument></ui:LogMessage.Message></ui:LogMessage>
                <ui:ExecuteQuery><ui:ExecuteQuery.Sql><InArgument x:TypeArguments="x:String">{value}</InArgument></ui:ExecuteQuery.Sql></ui:ExecuteQuery>
                <ui:InvokeCode Language="{(csharp ? "CSharp" : "VBNet")}" Code="{text}" /></Sequence>
                """, csharp: csharp);
            foreach (var rule in rules)
                Assert.DoesNotContain(rule.Inspect(workflow, rule).InspectionMessages, finding => finding.Message.Contains("could not finish", StringComparison.Ordinal));
        }
    }

    // Studio can use a label of the activity instead of the property name.
    [Theory]
    [InlineData("To", "Value")]
    [InlineData("SaveTo", "ValueToSave")]
    [InlineData("ToVariable", "SetValue")]
    public void ReadsAssignUnderEachLabel(string to, string value) =>
        Assert.Equal(1, Count("SUPER-SEC-001", $"""<Assign {to}="[dbPassword]" {value}="[&quot;{Password}&quot;]" />"""));

    // Without its rows, a Multiple Assign can have changed the program.
    [Theory]
    [InlineData("", 0)]
    [InlineData("""<ui:MultipleAssign />""", 1)]
    [InlineData("""<ui:MultipleAssign><ui:MultipleAssign.AssignOperations><Row /></ui:MultipleAssign.AssignOperations></ui:MultipleAssign>""", 1)]
    public void HiddenRowsOfMultipleAssignLeaveNoVariableConstant(string activity, int count) => Assert.Equal(count, Count("SUPER-SEC-005", $"""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="tool" Default="convert.exe" /></Sequence.Variables>
        {activity}<ui:StartProcess FileName="[tool]" /></Sequence>
        """));

    // Studio wraps the type of an argument in some models. The member is a String either way.
    [Theory]
    [InlineData("System.String, System.Private.CoreLib", "System.String")]
    [InlineData("System.Activities.InArgument`1[[System.String, System.Private.CoreLib, Version=6.0.0.0]], System.Activities", "System.String")]
    [InlineData("System.Activities.InArgument, System.Activities", "")]
    [InlineData("System.Collections.Generic.List`1[[System.String, mscorlib]], mscorlib", "System.Collections.Generic.List`1")]
    [InlineData(null, "")]
    public void ReadsTheTypeInsideAnArgument(string? type, string name) => Assert.Equal(name, WorkflowScan.TypeName(type));

    [Fact]
    public void NestedMembersStopAtAFixedDepth()
    {
        IPropertyModel? property = null;
        property = For<IPropertyModel>((member, _) => member switch
        {
            "get_DisplayName" => "Self",
            "get_Properties" => new[] { property! },
            _ => null
        });
        var activity = For<IActivityModel>((member, _) => member == "get_Properties" ? new[] { property } : null);
        Assert.Equal(["Self", "Self.Self", "Self.Self.Self", "Self.Self.Self.Self"], WorkflowScan.Members(activity).Select(member => member.Path));
    }

    private static int Count(string id, string activities, string? folder = null) =>
        RuleRunner.Run(id, Workflow(activities, folder)).InspectionMessages.Count;
}
