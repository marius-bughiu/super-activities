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

    // A copy of a query is still the query, whatever the number of copies.
    [Theory]
    [InlineData("q1", 1)]
    [InlineData("q2", 1)]
    [InlineData("q3", 1)]
    [InlineData("Q3", 1)]
    [InlineData("loop1", 0)]
    [InlineData("safe2", 0)]
    public void QueriesAreFollowedThroughCopies(string query, int count)
    {
        static string Assign(string to, string value) => $"""<Assign To="[{to}]" Value="[{value}]" />""";
        string names = string.Concat(new[] { "q1", "q2", "q3", "loop1", "loop2", "safe1", "safe2" }.Select(name =>
            $"""<Variable x:TypeArguments="x:String" Name="{name}" />"""));
        Assert.Equal(count, Count("SUPER-SEC-004", $"""
            <Sequence><Sequence.Variables>{names}</Sequence.Variables>
            {Assign("q3", "q2")}{Assign("q2", "q1")}{Assign("q1", "&quot;SELECT 1 WHERE Name = '&quot; &amp; customer &amp; &quot;'&quot;")}
            {Assign("loop1", "loop2")}{Assign("loop2", "loop1")}
            {Assign("safe1", "&quot;SELECT 1&quot;")}{Assign("safe2", "safe1")}
            <ui:ExecuteQuery Sql="[{query}]" /></Sequence>
            """));
    }

    // Only the hardcoded secret still matters after somebody disables a part of the workflow.
    [Theory]
    [InlineData("SUPER-SEC-001", "@@password@@", 1)]
    [InlineData("SUPER-SEC-003", "http://orders.contoso.com", 0)]
    [InlineData("SUPER-SEC-008", "[login.Password]", 0)]
    public void DefaultsInsideCommentOutCountOnlyAsText(string id, string value, int count)
    {
        string sequence = $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="ui:PasswordCredentials" Name="login" />
            <Variable x:TypeArguments="x:String" Name="password" Default="{Synthetic.Fill(value)}" /></Sequence.Variables></Sequence>
            """;
        Assert.Equal(1, Count(id, sequence));
        Assert.Equal(count, Count(id, $"<ui:CommentOut><ui:CommentOut.Body>{sequence}</ui:CommentOut.Body></ui:CommentOut>"));
    }

    // A disabled declaration says nothing about an active variable with the same name.
    [Fact]
    public void NamesInsideCommentOutDoNotDescribeActiveVariables()
    {
        static string Declare(string type, string name, string value) => $"""
            <Sequence.Variables><Variable x:TypeArguments="{type}" Name="{name}" Default="{value}" /></Sequence.Variables>
            """;
        static string Disabled(string variables) => $"<ui:CommentOut><ui:CommentOut.Body><Sequence>{variables}</Sequence></ui:CommentOut.Body></ui:CommentOut>";
        Assert.Equal(1, Count("SUPER-SEC-004", $"""
            <Sequence>{Disabled(Declare("x:Int32", "id", "1"))}<Sequence>{Declare("x:String", "id", "[in_Id]")}
            <ui:ExecuteQuery Sql="[&quot;SELECT 1 WHERE Id = &quot; &amp; id]" /></Sequence></Sequence>
            """));
        Assert.Equal(0, Count("SUPER-SEC-004", $"""
            <Sequence>{Disabled(Declare("x:String", "query", "[&quot;SELECT 1 WHERE Id = &quot; &amp; in_Id]"))}<Sequence>{Declare("x:String", "query", "SELECT 1")}
            <ui:ExecuteQuery Sql="[query]" /></Sequence></Sequence>
            """));
    }

    // What a file or the environment returns can change after the workflow is published.
    [Theory]
    [InlineData("File.ReadAllText(&quot;command.txt&quot;)", 1)]
    [InlineData("Environment.GetEnvironmentVariable(&quot;COMMAND&quot;)", 1)]
    [InlineData("Path.Combine(&quot;C:\\Tools&quot;, &quot;run.exe&quot;)", 0)]
    public void CommandsFromOutsideAreNotConstant(string value, int count)
    {
        foreach (bool csharp in new[] { false, true })
        {
            string text = csharp ? $"""<mca:CSharpValue x:TypeArguments="x:String" xmlns:mca="x">{value}</mca:CSharpValue>""" : $"[{value}]";
            string variable = csharp ? """<mca:CSharpValue x:TypeArguments="x:String" xmlns:mca="x">tool</mca:CSharpValue>""" : "[tool]";
            int Start(string variables, string file) => RuleRunner.Run("SUPER-SEC-005", Workflow($"""
                <Sequence>{variables}<ui:StartProcess><ui:StartProcess.FileName><InArgument x:TypeArguments="x:String">{file}</InArgument></ui:StartProcess.FileName></ui:StartProcess>
                <ui:InvokePowerShell x:TypeArguments="x:Object"><ui:InvokePowerShell.CommandText><InArgument x:TypeArguments="x:String">{file}</InArgument></ui:InvokePowerShell.CommandText></ui:InvokePowerShell></Sequence>
                """, csharp: csharp)).InspectionMessages.Count;
            Assert.Equal(2 * count, Start("", text));
            Assert.Equal(2 * count, Start($"""
                <Sequence.Variables><Variable x:TypeArguments="x:String" Name="tool"><Variable.Default>{(csharp ? text : $"<VisualBasicValue ExpressionText=\"{value}\" />")}</Variable.Default></Variable></Sequence.Variables>
                """, variable));
        }
    }

    // Reading the callback leaves validation as it is.
    [Theory]
    [InlineData("handler.ServerCertificateCustomValidationCallback = (a, b, c, d) => true;", true, 1)]
    [InlineData("handler.ServerCertificateCustomValidationCallback ??= accept;", true, 1)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback += delegate { return true; };", true, 1)]
    [InlineData("var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };", true, 1)]
    [InlineData("RemoteCertificateValidationCallback accept = (a, b, c, d) => true;", true, 1)]
    [InlineData("RemoteCertificateValidationCallback? accept = new(Accept);", true, 1)]
    [InlineData("Use(new System.Net.Security.RemoteCertificateValidationCallback(Accept));", true, 1)]
    [InlineData("var current = handler.ServerCertificateCustomValidationCallback;", true, 0)]
    [InlineData("RemoteCertificateValidationCallback current = ServicePointManager.ServerCertificateValidationCallback;", true, 0)]
    [InlineData("if (handler.ServerCertificateCustomValidationCallback == null) return;", true, 0)]
    [InlineData("handler.ServerCertificateCustomValidationCallback = null;", true, 0)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback -= accept;", true, 0)]
    [InlineData("bool Check(RemoteCertificateValidationCallback callback) { return callback != null; }", true, 0)]
    [InlineData("var s = new SslStream(stream, false, (RemoteCertificateValidationCallback)((a, b, c, d) => true));", true, 1)]
    [InlineData("Use((System.Net.Security.RemoteCertificateValidationCallback)Accept);", true, 1)]
    [InlineData("Use((RemoteCertificateValidationCallback)null);", true, 0)]
    [InlineData("handler.RemoteCertificateValidationCallback = (RemoteCertificateValidationCallback)null;", true, 0)]
    [InlineData("handler.RemoteCertificateValidationCallback = (RemoteCertificateValidationCallback)Accept;", true, 1)]
    [InlineData("handler.RemoteCertificateValidationCallback = default(RemoteCertificateValidationCallback);", true, 0)]
    [InlineData("var type = typeof(RemoteCertificateValidationCallback); Use(type);", true, 0)]
    [InlineData("if (current is RemoteCertificateValidationCallback) return;", true, 0)]
    [InlineData("var copy = (RemoteCertificateValidationCallback)ServicePointManager.ServerCertificateValidationCallback;", true, 0)]
    [InlineData("Dim s = New SslStream(client.GetStream(), False, CType(AddressOf Accept, RemoteCertificateValidationCallback))", false, 1)]
    [InlineData("Use(directcast(accept, System.Net.Security.RemoteCertificateValidationCallback))", false, 1)]
    [InlineData("Use(CType(Nothing, RemoteCertificateValidationCallback))", false, 0)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback = CType(Nothing, RemoteCertificateValidationCallback)", false, 0)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback = CType(AddressOf Accept, RemoteCertificateValidationCallback)", false, 1)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback = Function(a, b, c, d) True", false, 1)]
    [InlineData("servicepointmanager.servercertificatevalidationcallback = addressof Accept", false, 1)]
    [InlineData("Dim accept As New RemoteCertificateValidationCallback(AddressOf Check)", false, 1)]
    [InlineData("Dim accept As RemoteCertificateValidationCallback = AddressOf Check", false, 1)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback = nothing", false, 0)]
    [InlineData("Dim current = ServicePointManager.ServerCertificateValidationCallback", false, 0)]
    [InlineData("If ServicePointManager.ServerCertificateValidationCallback Is Nothing Then Return", false, 0)]
    public void OnlyAChangeOfTheCertificateCallbackCounts(string code, bool csharp, int count) => Assert.Equal(count,
        Count("SUPER-SEC-003", $"""<ui:InvokeCode Language="{(csharp ? "CSharp" : "VBNet")}" Code="{SecurityElement.Escape(code)}" />"""));

    [Theory]
    [InlineData("[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }", 1)]
    [InlineData("[Net.ServicePointManager]::ServerCertificateValidationCallback = [System.Net.Security.RemoteCertificateValidationCallback]{ $true }", 1)]
    [InlineData("$accept = [System.Net.Security.RemoteCertificateValidationCallback]{ $true }", 1)]
    [InlineData("Add-Type 'RemoteCertificateValidationCallback accept = (a, b, c, d) => true;'", 1)]
    [InlineData("[Net.ServicePointManager]::ServerCertificateValidationCallback = $null", 0)]
    [InlineData("$current = [Net.ServicePointManager]::ServerCertificateValidationCallback", 0)]
    [InlineData("if ([Net.ServicePointManager]::ServerCertificateValidationCallback -eq $null) { exit }", 0)]
    public void ScriptsThatOnlyReadTheCertificateCallbackAreFine(string script, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-003", $"""<ui:InvokePowerShell CommandText="{SecurityElement.Escape(script)}" />"""));

    // An assignment has its target and its value in two arguments.
    [Theory]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback", "Function(a, b, c, d) True", 1)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback", "accept", 1)]
    [InlineData("ServicePointManager.ServerCertificateValidationCallback", "nothing", 0)]
    [InlineData("current", "ServicePointManager.ServerCertificateValidationCallback", 0)]
    public void AssigningTheCertificateCallbackCounts(string to, string value, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-003", $"""<Assign To="[{to}]" Value="[{value}]" />"""));

    // Studio does not escape the quotes in a literal, so its text cannot be read as an expression.
    [Theory]
    [InlineData("$null", 0)]
    [InlineData("{ $true }", 1)]
    public void AssignedScriptsAreText(string value, int count) => Assert.Equal(count, Count("SUPER-SEC-003", $"""
        <Assign To="[script]"><Assign.Value><InArgument x:TypeArguments="x:String">powershell -Command "[Net.ServicePointManager]::ServerCertificateValidationCallback = {value}"</InArgument></Assign.Value></Assign>
        """));

    // Studio analyzes on every edit. These sources have no line that a person would write.
    [Theory]
    [InlineData("String.Equals(", "password,", ")")]
    [InlineData("", "String.Equals(password,", "")]
    [InlineData("", "New NetworkCredential(a, b, c).Password ", "")]
    [InlineData("New NetworkCredential(", "a,", "b).Password")]
    [InlineData("", "RemoteCertificateValidationCallback = a.", "")]
    [InlineData("", "a.ServerCertificateValidationCallback(", "")]
    [InlineData("", "CType(RemoteCertificateValidationCallback)=", "")]
    [InlineData("text.Replace(", "password&amp;", "1)")]
    [InlineData("", "((", "New Regex(1)).Replace(password, 1)")]
    [InlineData("Dim x As ", "a.", "b")]
    public void RepeatedSourceDoesNotStallTheRules(string start, string unit, string end)
    {
        string source = start + string.Concat(Enumerable.Repeat(unit, 100_000 / unit.Length)) + end;
        var workflow = Workflow($"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" /></Sequence.Variables>
            <ui:LogMessage Message="[{source}]" /><ui:InvokeCode Language="VBNet" Code="{source}" /></Sequence>
            """);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var rule in RuleRunner.Rules().OfType<Rule<IWorkflowModel>>())
            Assert.DoesNotContain(rule.Inspect(workflow, rule).InspectionMessages, finding => finding.Message.Contains("could not finish", StringComparison.Ordinal));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(90), watch.Elapsed.ToString());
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
    [InlineData("""<InvokeMethod><InvokeMethod.Parameters><InOutArgument x:TypeArguments="x:String" x:Key="inout_ApiToken">[answer]</InOutArgument></InvokeMethod.Parameters></InvokeMethod>""", 1)]
    [InlineData("""<InvokeMethod><InvokeMethod.Parameters><InArgument x:TypeArguments="x:String" x:Key="in_ApiToken">[answer]</InArgument></InvokeMethod.Parameters></InvokeMethod>""", 0)]
    public void TextOutputsWithACredentialNameAreCredentials(string activity, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-006", $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="answer" /></Sequence.Variables>
            {activity}<ui:LogMessage Message="[answer]" /></Sequence>
            """));

    // The analysis of a Sequence can start at its end, so each copy can come before the variable that it reads.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACredentialIsFollowedThroughManyCopies(bool backwards)
    {
        const int Count = 10000;
        var copies = Enumerable.Range(1, Count).Select(i => $"""
            <Assign><Assign.To><OutArgument x:TypeArguments="x:String">[copy{i}]</OutArgument></Assign.To>
            <Assign.Value><InArgument x:TypeArguments="x:String">[{(i == 1 ? "password" : $"copy{i - 1}")}]</InArgument></Assign.Value></Assign>
            """);
        var workflow = Workflow($"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" />
            {string.Concat(Enumerable.Range(1, Count).Select(i => $"<Variable x:TypeArguments=\"x:String\" Name=\"copy{i}\" />"))}</Sequence.Variables>
            {string.Concat(backwards ? copies.Reverse() : copies)}<ui:LogMessage Message="[copy{Count}]" /></Sequence>
            """);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Single(RuleRunner.Run("SUPER-SEC-006", workflow).InspectionMessages);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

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
    [InlineData("password isnot nothing", 0)]
    [InlineData("password ISNOT Nothing", 0)]
    [InlineData("password Like &quot;a*&quot;", 0)]
    [InlineData("password &lt; &quot;m&quot;", 0)]
    [InlineData("password.Trim &gt; &quot;m&quot;", 0)]
    [InlineData("&quot;m&quot; &lt;= password", 0)]
    [InlineData("If(&quot;m&quot; &gt;= CStr(Config(&quot;ApiToken&quot;)), &quot;a&quot;, &quot;b&quot;)", 0)]
    [InlineData("If(password &lt; &quot;m&quot;, password, &quot;&quot;)", 1)]
    [InlineData("String.Equals(password, &quot;expected&quot;)", 0)]
    [InlineData("String.Equals(&quot;expected&quot;, password.Trim, StringComparison.Ordinal)", 0)]
    [InlineData("&quot;expected&quot;.Equals(Config(&quot;ApiToken&quot;))", 0)]
    [InlineData("allowed.Contains(password)", 0)]
    [InlineData("System.Text.RegularExpressions.Regex.IsMatch(password, &quot;[0-9]&quot;).ToString", 0)]
    [InlineData("If(String.Equals(password, &quot;a&quot;), password, &quot;b&quot;)", 1)]
    [InlineData("String.Concat(&quot;a&quot;, password)", 1)]
    [InlineData("(&quot;a&quot;, password)", 1)]
    [InlineData("(New NetworkCredential(&quot;&quot;, login)).Password.Length", 0)]
    [InlineData("marshal.ptrtostringbstr(marshal.securestringtobstr(login))", 1)]
    // Replace drops the text that it looks for, and keeps the other arguments.
    [InlineData("text.Replace(password, &quot;***&quot;)", 0)]
    [InlineData("text.Replace(password.Trim &amp; &quot;;&quot;, &quot;***&quot;)", 0)]
    [InlineData("exception.Message.Replace(CStr(Config(&quot;ApiToken&quot;)), &quot;***&quot;)", 0)]
    [InlineData("System.Text.RegularExpressions.Regex.Replace(text, password, &quot;***&quot;)", 0)]
    [InlineData("Replace(text, password, &quot;***&quot;)", 0)]
    [InlineData("Microsoft.VisualBasic.Strings.Replace(text, password, &quot;***&quot;)", 0)]
    [InlineData("text.Replace(&quot;***&quot;, password)", 1)]
    [InlineData("text.Replace(newValue:=password, oldValue:=&quot;***&quot;)", 1)]
    [InlineData("password.Replace(&quot;a&quot;, &quot;b&quot;)", 1)]
    [InlineData("Replace(password, &quot;a&quot;, &quot;b&quot;)", 1)]
    [InlineData("Regex.Replace(password, &quot;a&quot;, &quot;b&quot;)", 1)]
    [InlineData("Regex.Replace(text, &quot;a&quot;, password)", 1)]
    [InlineData("New Regex(&quot;a&quot;).Replace(password, &quot;b&quot;)", 1)]
    [InlineData("(New Regex(&quot;a&quot;)).Replace(password, &quot;b&quot;)", 1)]
    [InlineData("pattern.Replace(password, &quot;b&quot;)", 1)]
    // A position, a number of matches and the success of a search say as little as a length.
    [InlineData("password.IndexOf(&quot;x&quot;)", 0)]
    [InlineData("InStr(password, &quot;x&quot;)", 0)]
    [InlineData("password.Any(AddressOf Char.IsDigit)", 0)]
    [InlineData("Regex.Match(password, &quot;[0-9]&quot;).Success", 0)]
    [InlineData("Regex.Match(password, &quot;[0-9]&quot;).Value", 1)]
    [InlineData("(password &amp; &quot;a&quot;).Length", 0)]
    // The sign compares in an expression and stores a value in an initializer.
    [InlineData("JsonConvert.SerializeObject(New With {.pass = password})", 1)]
    [InlineData("JsonConvert.SerializeObject(New With {.user = &quot;a&quot;, Key .pass = password})", 1)]
    [InlineData("JsonConvert.SerializeObject(New With {.valid = password = &quot;a&quot;})", 0)]
    [InlineData("JsonConvert.SerializeObject({password = &quot;a&quot;})", 0)]
    // Only the password argument can hold a protected password.
    [InlineData("New NetworkCredential(user, &quot;&quot;).Password", 0)]
    [InlineData("New NetworkCredential(user, String.Empty, domain).Password", 0)]
    [InlineData("New NetworkCredential(password:=&quot;&quot;, userName:=user).Password", 0)]
    [InlineData("New NetworkCredential(password:=login, userName:=&quot;&quot;).Password", 1)]
    [InlineData("Connect(password:=1)", 0)]
    [InlineData("Connect(password:=password)", 1)]
    [InlineData("New NetworkCredential(Lookup(user, 1), login, domain).Password", 1)]
    // Not a value of the row, and no lookup at all.
    [InlineData("dt.Columns(&quot;Password&quot;).Ordinal", 0)]
    [InlineData("(&quot;Password&quot;)", 0)]
    [InlineData("Wrap(New NetworkCredential(&quot;&quot;, login)).Password", 0)]
    public void LogsOfAValueDifferFromLogsOfACheck(string message, int count) => Assert.Equal(count, Count("SUPER-SEC-006", $"""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" />
        <Variable x:TypeArguments="str:Regex" Name="pattern" xmlns:str="clr-namespace:System.Text.RegularExpressions;assembly=System.Text.RegularExpressions" /></Sequence.Variables>
        <ui:LogMessage Message="[{message}]" /></Sequence>
        """));

    // A masked copy is no credential, and "=" in C# never compares.
    [Theory]
    [InlineData("safe", 0)]
    [InlineData("text.Replace(password, &quot;***&quot;)", 0)]
    [InlineData("JsonConvert.SerializeObject(new { user = &quot;a&quot;, pass = password })", 1)]
    [InlineData("JsonConvert.SerializeObject(new { password = &quot;a&quot; })", 0)]
    [InlineData("JsonConvert.SerializeObject(new { valid = password == &quot;a&quot; })", 0)]
    public void LogsOfAValueDifferFromLogsOfACheckInCSharp(string message, int count)
    {
        static string Value(string text) => $"""<InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">{text}</CSharpValue></InArgument>""";
        Assert.Equal(count, RuleRunner.Run("SUPER-SEC-006", Workflow($"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="password" /><Variable x:TypeArguments="x:String" Name="safe" /></Sequence.Variables>
            <Assign><Assign.To><OutArgument x:TypeArguments="x:String"><CSharpReference x:TypeArguments="x:String">safe</CSharpReference></OutArgument></Assign.To>
            <Assign.Value>{Value("text.Replace(password, &quot;***&quot;)")}</Assign.Value></Assign>
            <ui:LogMessage><ui:LogMessage.Message>{Value(message)}</ui:LogMessage.Message></ui:LogMessage></Sequence>
            """, csharp: true)).InspectionMessages.Count);
    }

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

    // SUPER-SEC-008 describes the conversion itself, so a check of the result does not matter there.
    [Theory]
    [InlineData("New NetworkCredential(user, &quot;&quot;).Password", 0)]
    [InlineData("New NetworkCredential(user, secrets(&quot;OrderSystem&quot;)).Password", 1)]
    [InlineData("Marshal.ptrtostringbstr(Marshal.SecureStringToBSTR(secrets(&quot;OrderSystem&quot;)))", 1)]
    public void ConversionsNeedAProtectedValue(string value, int count)
    {
        Assert.Equal(count, Count("SUPER-SEC-008", $"""<Assign To="[text]" Value="[{value}]" />"""));
        Assert.Equal(count, Count("SUPER-SEC-008", $"""<ui:InvokeCode Language="VBNet" Code="text = {value}" />"""));
    }

    // The constructor also has an overload for a String, which was never protected.
    [Theory]
    [InlineData("plain", 0)]
    [InlineData("plain.Trim()", 0)]
    [InlineData("&quot;a&quot; &amp; secrets(&quot;OrderSystem&quot;)", 0)]
    [InlineData("secrets(&quot;OrderSystem&quot;).ToString()", 0)]
    [InlineData("CStr(secrets(&quot;OrderSystem&quot;))", 0)]
    [InlineData("CObj(secrets(&quot;OrderSystem&quot;))", 1)]
    [InlineData("If(ready, plain, secrets(&quot;OrderSystem&quot;))", 1)]
    public void PlainTextIsNoProtectedValue(string password, int count)
    {
        string value = $"New NetworkCredential(&quot;&quot;, {password}).Password";
        const string Variables = """<Sequence.Variables><Variable x:TypeArguments="x:String" Name="plain" /><Variable x:TypeArguments="x:Boolean" Name="ready" /></Sequence.Variables>""";
        Assert.Equal(count, Count("SUPER-SEC-008", $"""<Sequence>{Variables}<Assign To="[text]" Value="[{value}]" /></Sequence>"""));
        Assert.Equal(count, Count("SUPER-SEC-008", $"""
            <ui:InvokeCode Language="VBNet" Code="text = {value}"><ui:InvokeCode.Arguments>
            <InArgument x:TypeArguments="x:String" x:Key="plain">a</InArgument><InArgument x:TypeArguments="x:Boolean" x:Key="ready">[True]</InArgument>
            </ui:InvokeCode.Arguments></ui:InvokeCode>
            """));
    }

    [Theory]
    [InlineData("VBNet", "Dim value As String = Read()&#xA;text = New NetworkCredential(&quot;&quot;, value).Password", 0)]
    [InlineData("VBNet", "Dim value = Read()&#xA;text = New NetworkCredential(&quot;&quot;, value).Password", 1)]
    [InlineData("VBNet", "Dim value As SecureString = Read()&#xA;text = New NetworkCredential(&quot;&quot;, value).Password", 1)]
    [InlineData("CSharp", "string value = Read(); text = new NetworkCredential(&quot;&quot;, value).Password;", 0)]
    [InlineData("CSharp", "var value = Read(); text = new NetworkCredential(&quot;&quot;, value).Password;", 1)]
    [InlineData("CSharp", "System.Security.SecureString value = Read(); text = new NetworkCredential(&quot;&quot;, value).Password;", 1)]
    // Another block can declare the name again with the other type.
    [InlineData("CSharp", "{ string value = Read(); } { SecureString value = Read(); text = new NetworkCredential(&quot;&quot;, value).Password; }", 1)]
    public void TheTypeInCodeTellsAProtectedValue(string language, string code, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-008", $"""<ui:InvokeCode Language="{language}" Code="{code}" />"""));

    // Both results of a condition are hardcoded, and an old statement in a comment still ships.
    [Theory]
    [InlineData("CSharp", "var password = ready ? \"@@\" : \"Rose-Field-1234\";", 1)]
    [InlineData("CSharp", "var password = Read() ?? \"@@\";", 1)]
    [InlineData("CSharp", "var password = mode == \"@@\" ? first : second;", 0)]
    [InlineData("VBNet", "Rem Connect(\"Server=orders;Password=@@\")", 1)]
    [InlineData("VBNet", "Dim password = If(mode = \"production\", \"@@\", Read())", 1)]
    public void FindsCredentialsBehindConditionsAndRemarks(string language, string code, int count) => Assert.Equal(count,
        Count("SUPER-SEC-001", $"""<ui:InvokeCode Language="{language}" Code="{SecurityElement.Escape(code.Replace("@@", "Tulip" + "-River-" + "4821", StringComparison.Ordinal))}" />"""));

    // Native code returns other text through a pointer too.
    [Theory]
    [InlineData("CSharp", "var ptr = Marshal.StringToHGlobalUni(&quot;order&quot;); text = Marshal.PtrToStringUni(ptr);", 0)]
    [InlineData("CSharp", "text = Marshal.PtrToStringUni(GetCommandLineW());", 0)]
    [InlineData("CSharp", "IntPtr ptr = IntPtr.Zero; try { ptr = Marshal.SecureStringToCoTaskMemUnicode(value); text = Marshal.PtrToStringUni(ptr); } finally { Marshal.ZeroFreeCoTaskMemUnicode(ptr); }", 1)]
    [InlineData("VBNet", "Dim ptr As IntPtr = marshal.securestringtobstr(value)&#xA;text = marshal.ptrtostringbstr(ptr)", 1)]
    public void OnlyThePointerOfASecureStringIsACredential(string language, string code, int count) =>
        Assert.Equal(count, Count("SUPER-SEC-008", $"""<ui:InvokeCode Language="{language}" Code="{code}" />"""));

    [Theory]
    [InlineData("Marshal.SecureStringToBSTR(value)", 1)]
    [InlineData("Marshal.StringToBSTR(value)", 0)]
    public void FollowsAPointerThroughAVariable(string source, int count) => Assert.Equal(count, Count("SUPER-SEC-008", $"""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="s:IntPtr" Name="ptr" xmlns:s="clr-namespace:System;assembly=System.Private.CoreLib" /></Sequence.Variables>
        <Assign To="[PTR]" Value="[{source}]" /><Assign To="[text]" Value="[Marshal.PtrToStringBSTR(ptr)]" /></Sequence>
        """));

    [Theory]
    [InlineData("in_Password", 1)]
    [InlineData("nothing", 0)]
    [InlineData("&quot;&quot;", 0)]
    [InlineData("vbNullString", 0)]
    [InlineData("String.Empty", 0)]
    [InlineData("system.string.empty", 0)]
    [InlineData("in_Password &amp; String.Empty", 1)]
    [InlineData("settings.Empty", 1)]
    public void AnEmptyArgumentNeedsNoPrivateMark(string value, int count)
    {
        File.WriteAllText(Path.Combine(_folder, "project.json"), """{ "targetFramework": "Windows" }""");
        Assert.Equal(count, Count("SUPER-SEC-007", $"""<ui:HttpClient Password="[{value}]" />""", _folder));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(ProjectFiles.MaxBytes, 0)]
    public void AnOversizedProjectFileIsNotRead(int spaces, int count)
    {
        File.WriteAllText(Path.Combine(_folder, "project.json"), """{ "targetFramework": "Windows" }""" + new string(' ', spaces));
        Assert.Equal(count, Count("SUPER-SEC-007", """<ui:HttpClient Password="[in_Password]" />""", _folder));
    }

    [Theory]
    [InlineData("in_Password", 1)]
    [InlineData("null", 0)]
    [InlineData("string.Empty", 0)]
    [InlineData("String.Empty", 0)]
    public void AnEmptyArgumentNeedsNoPrivateMarkInCSharp(string value, int count)
    {
        File.WriteAllText(Path.Combine(_folder, "project.json"), """{ "targetFramework": "Windows" }""");
        Assert.Equal(count, RuleRunner.Run("SUPER-SEC-007", Workflow($"""
            <ui:HttpClient><ui:HttpClient.Password><InArgument x:TypeArguments="x:String"><CSharpValue x:TypeArguments="x:String">{value}</CSharpValue></InArgument></ui:HttpClient.Password></ui:HttpClient>
            """, _folder, csharp: true)).InspectionMessages.Count);
    }

    // A number or a date cannot carry a second command.
    [Theory]
    [InlineData("s:SByte", 0)]
    [InlineData("s:UInt16", 0)]
    [InlineData("s:UInt32", 0)]
    [InlineData("s:UInt64", 0)]
    [InlineData("s:DateOnly", 0)]
    [InlineData("s:TimeOnly", 0)]
    [InlineData("s:Nullable(x:Int32)", 0)]
    [InlineData("x:Int32", 0)]
    [InlineData("x:Char", 1)]
    [InlineData("x:String", 1)]
    public void OnlyTextInAQueryOrCommandCounts(string type, int count)
    {
        string Run(string activity) => $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="{type}" Name="count" xmlns:s="clr-namespace:System;assembly=System.Private.CoreLib" /></Sequence.Variables>
            {activity}</Sequence>
            """;
        Assert.Equal(count, Count("SUPER-SEC-004", Run("""<ui:ExecuteQuery Sql="[&quot;SELECT TOP &quot; &amp; count.ToString &amp; &quot; * FROM Orders&quot;]" />""")));
        Assert.Equal(count, Count("SUPER-SEC-005", Run("""<ui:StartProcess FileName="convert.exe" Arguments="[&quot;/copies &quot; &amp; count.ToString]" />""")));
    }

    // Two blocks or loops often use one name for different types.
    [Theory]
    [InlineData("x:String", "x:Int32", false)]
    [InlineData("x:Int32", "x:String", false)]
    [InlineData("x:String", "x:Int32", true)]
    [InlineData("x:Int32", "x:String", true)]
    public void AnActivityReadsTheNameAroundIt(string first, string second, bool loops)
    {
        string Block(string type)
        {
            string body = $"""
                <ui:ExecuteQuery DisplayName="{type}" Sql="[&quot;SELECT 1 FROM Orders WHERE Id = &quot; &amp; item.ToString]" />
                <ui:StartProcess DisplayName="{type}" FileName="[item.ToString]" />
                """;
            return loops ? $"""
                <ui:ForEach><ui:ForEach.Body><ActivityAction x:TypeArguments="{type}">
                  <ActivityAction.Argument><DelegateInArgument x:TypeArguments="{type}" Name="item" /></ActivityAction.Argument><Sequence>{body}</Sequence>
                </ActivityAction></ui:ForEach.Body></ui:ForEach>
                """ : $"""<Sequence><Sequence.Variables><Variable x:TypeArguments="{type}" Name="item" /></Sequence.Variables>{body}</Sequence>""";
        }
        var workflow = Workflow(Block(first) + Block(second));
        Assert.StartsWith("\"x:String\":", Assert.Single(Messages("SUPER-SEC-004", workflow)));
        Assert.StartsWith("\"x:String\":", Assert.Single(Messages("SUPER-SEC-005", workflow)));
        // The inner declaration wins over the outer one.
        workflow = Workflow(Block("x:Int32").Replace("<ui:StartProcess", Block("x:String") + "<ui:StartProcess", StringComparison.Ordinal));
        Assert.Equal(1, Messages("SUPER-SEC-005", workflow).Count(message => message.StartsWith("\"x:String\":", StringComparison.Ordinal)));
        Assert.Single(Messages("SUPER-SEC-005", workflow));
    }

    [Fact]
    public void AnActivityOutsideOfTheModelReadsEveryName()
    {
        var scan = new WorkflowScan(Workflow("""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:Int32" Name="path" /></Sequence.Variables></Sequence>
            <WriteLine Text="[path.ToString &amp; other]" />
            """));
        var line = scan.Activities.Single(activity => activity.DisplayName == "WriteLine");
        var member = WorkflowScan.Member(line, "Text")!.Value.Model;
        foreach (var activity in new[] { line, null })
            Assert.Equal(("System.Int32", null), (scan.Read(activity, member).TypeOf("PATH"), scan.Read(activity, member).TypeOf("other")));
    }

    // The model does not tell the variables of one state from those of another.
    [Theory]
    [InlineData("x:String", "x:Int32", 1)]
    [InlineData("x:Int32", "x:String", 1)]
    [InlineData("x:Int32", "x:Boolean", 0)]
    public void StatesWithDifferentTypesCanHoldText(string first, string second, int count)
    {
        static string State(string type, string content) => $"""
            <State><State.Variables><Variable x:TypeArguments="{type}" Name="id" /></State.Variables><State.Entry>{content}</State.Entry></State>
            """;
        Assert.Equal(count, Count("SUPER-SEC-005", $"""
            <StateMachine>{State(first, """<ui:StartProcess FileName="[id.ToString]" />""")}{State(second, "<Sequence />")}</StateMachine>
            """));
    }

    // The loop gives the name another value than the constant of the first block.
    [Fact]
    public void ALoopVariableIsNoConstant() => Assert.Contains(Messages("SUPER-SEC-005", Workflow("""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="tool" Default="notepad.exe" /></Sequence.Variables></Sequence>
        <ui:ForEach><ui:ForEach.Body><ActivityAction x:TypeArguments="x:String">
          <ActivityAction.Argument><DelegateInArgument x:TypeArguments="x:String" Name="tool" /></ActivityAction.Argument>
          <ui:StartProcess DisplayName="Open" FileName="[tool]" />
        </ActivityAction></ui:ForEach.Body></ui:ForEach>
        """)), message => message.StartsWith("\"Open\":", StringComparison.Ordinal));

    [Theory]
    [InlineData("x:String", "s:SecureString")]
    [InlineData("s:SecureString", "x:String")]
    public void OnlyThePlainPasswordCountsWhenBlocksShareTheName(string first, string second)
    {
        static string Block(string type) => $"""
            <Sequence xmlns:s="clr-namespace:System.Security;assembly=System.Private.CoreLib">
              <Sequence.Variables><Variable x:TypeArguments="{type}" Name="password" /></Sequence.Variables>
              <ui:LogMessage DisplayName="{type}" Message="[password]" />
            </Sequence>
            """;
        Assert.StartsWith("\"x:String\":", Assert.Single(Messages("SUPER-SEC-006", Workflow(Block(first) + Block(second)))));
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
    [InlineData("System.Nullable`1[[System.UInt32, mscorlib]], mscorlib", "System.UInt32")]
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
