using System.Text.Json;
using Xunit;
using static Super.Governance.Activities.Tests.RuleRegistrationTests;

namespace Super.Governance.Activities.Tests;

// The fixtures SUPER-AI-003 to 007 cover the usual cases. These are the messages, the limits and the order of steps.
public sealed class AiRuleTests
{
    private const string Ask = """
        <ai:GenerateChatCompletion DisplayName="Ask" xmlns:ai="clr-namespace:UiPath.OpenAI.IntegrationService.Activities">
          <ai:GenerateChatCompletion.Response><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ai:GenerateChatCompletion.Response>
        </ai:GenerateChatCompletion>
        """;
    private const string Run = """<ui:StartProcess DisplayName="Run" FileName="convert.exe" Arguments="[answer]" />""";

    private static string Body(string activities) => $"""
        <Sequence DisplayName="Body"><Sequence.Variables>
          <Variable x:TypeArguments="x:String" Name="answer" /><Variable x:TypeArguments="x:String" Name="copy" /><Variable x:TypeArguments="x:Boolean" Name="valid" />
          <Variable x:TypeArguments="x:Int32" Name="number" />
        </Sequence.Variables>{activities}</Sequence>
        """;

    // With a file, because the model does not show the condition of a loop.
    private static string[] Find(string id, string activities, params (string, string?)[] parameters)
    {
        string folder = Directory.CreateTempSubdirectory("super-ai-rules-").FullName;
        try { return Messages(id, Workflow(Body(activities), folder), parameters); }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string Set(string target, string value, string type = "x:String") => $"""
        <Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="{type}">[{target}]</OutArgument></Assign.To>
          <Assign.Value><InArgument x:TypeArguments="{type}">[{System.Security.SecurityElement.Escape(value)}]</InArgument></Assign.Value></Assign>
        """;

    private static string If(string condition, string then, string otherwise = "") => $"""
        <If DisplayName="If" xmlns:s="clr-namespace:System"><If.Condition><InArgument x:TypeArguments="x:Boolean">[{System.Security.SecurityElement.Escape(condition)}]</InArgument></If.Condition>
          <If.Then><Sequence DisplayName="Then">{then}</Sequence></If.Then><If.Else><Sequence DisplayName="Else">{otherwise}</Sequence></If.Else></If>
        """;

    [Theory]
    [InlineData("RenderTemplate")]
    [InlineData("RenderTemplateFile")]
    public void ATemplateKeepsTheTextOfADocument(string activity) => Assert.Single(Find("SUPER-AI-004", """
        <pdf:ReadPDFText DisplayName="Read" Text="[copy]" xmlns:pdf="clr-namespace:UiPath.PDF.Activities" />
        <sa:NAME DisplayName="Fill" xmlns:sa="clr-namespace:Super.Activities">
          <sa:NAME.Data><InArgument x:TypeArguments="x:Object">[New Dictionary(Of String, Object) From {{"mail", copy}}]</InArgument></sa:NAME.Data>
          <sa:NAME.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></sa:NAME.Result>
        </sa:NAME>
        <ai:GenerateChatCompletion DisplayName="Ask" Prompt="[answer]" xmlns:ai="clr-namespace:UiPath.OpenAI.IntegrationService.Activities" />
        """.Replace("NAME", activity)));

    [Fact]
    public void RunCodingAgentIsAnAiStep()
    {
        const string agent = """
            <ca:RunCodingAgent DisplayName="Agent" Prompt="[copy]" xmlns:ca="clr-namespace:Super.CodingAgents.Activities">
              <ca:RunCodingAgent.Text><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ca:RunCodingAgent.Text>
            </ca:RunCodingAgent>
            """;
        Assert.Single(Find("SUPER-AI-003", agent + Run));
        Assert.Single(Find("SUPER-AI-004", """<pdf:ReadPDFText DisplayName="Read" Text="[copy]" xmlns:pdf="clr-namespace:UiPath.PDF.Activities" />""" + agent));
        Assert.Single(Find("SUPER-AI-007", $"""<While DisplayName="Again" Condition="[valid]">{agent}</While>"""));
    }

    [Fact]
    public void AFindingNamesTheAiStepTheVariableAndTheUse()
    {
        Assert.Equal(["\"Run\": Arguments uses answer, which holds output of the AI step \"Ask\". The workflow does not check it."], Find("SUPER-AI-003", Ask + Run));
        Assert.Equal(["\"Ask\": Prompt sends contract to an AI step. It holds text from a document that \"Read\" read, and no guardrail screens it."],
            Messages("SUPER-AI-004", Workflow("""
                <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="contract" /></Sequence.Variables>
                  <pdf:ReadPDFText DisplayName="Read" Text="[contract]" xmlns:pdf="clr-namespace:UiPath.PDF.Activities" />
                  <ai:GenerateChatCompletion DisplayName="Ask" Prompt="[contract]" xmlns:ai="clr-namespace:UiPath.OpenAI.IntegrationService.Activities" />
                </Sequence>
                """)));
    }

    [Theory]
    [InlineData("answer.ToLower", 1)]
    [InlineData("\"/c \" & JObject.Parse(answer)(\"command\").ToString", 1)]
    [InlineData("String.Format(\"/in {0}\", answer)", 1)]
    [InlineData("answer.Replace(\"`\", \"\")", 1)]
    [InlineData("answer.Length.ToString", 0)]
    [InlineData("\"/page \" & Integer.Parse(answer) & copy", 0)]
    [InlineData("commands(answer)", 0)]
    [InlineData("\"https://orders.contoso.com/?q=\" & Uri.EscapeDataString(answer)", 0)]
    [InlineData("If(answer.StartsWith(\"y\"), \"/a\", \"/b\")", 0)]
    [InlineData("If(answer.StartsWith(\"y\"), answer, \"/b\")", 0)]
    [InlineData("If(allowed.Contains(answer.Trim), \"/a \" & answer, \"/b\")", 0)]
    [InlineData("If(answer = \"\", \"/b\", answer)", 1)]
    [InlineData("If(answer Is Nothing, \"/b\", answer)", 1)]
    [InlineData("If(allowed.Contains(copy), answer, \"/b\")", 1)]
    [InlineData("answer.Substring(answer.IndexOf(\"{\"))", 1)]
    [InlineData("If(answer.IndexOf(\"&\") < 0, answer, \"/b\")", 0)]
    [InlineData("If(InStr(answer, \"&\") > 0, \"/b\", answer)", 0)]
    public void OnlyTheTextOfTheAnswerCounts(string expression, int count) => Assert.Equal(count,
        Find("SUPER-AI-003", Ask + $"""<ui:StartProcess DisplayName="Run" FileName="convert.exe" Arguments="[{System.Security.SecurityElement.Escape(expression)}]" />""").Length);

    [Fact]
    public void OnlyAStepThatRunsBeforeTheUseCounts()
    {
        int Count(string activities) => Find("SUPER-AI-003", activities).Length;
        Assert.Equal(1, Count(Ask + Run));
        Assert.Equal(0, Count(Run + Ask));
        Assert.Equal(0, Count(Ask + Set("answer", "\"/quiet\"") + Run));
        Assert.Equal(1, Count(Ask + If("valid", Set("answer", "\"/quiet\"")) + Run));
        Assert.Equal(1, Count(If("valid", Ask) + Run));
        Assert.Equal(0, Count(If("valid", Ask, Run)));
        Assert.Equal(1, Count(If("valid", Ask + Run)));
        Assert.Equal(0, Count(If("valid", Ask + Set("answer", "\"/quiet\"")) + Run));
        Assert.Equal(1, Count(Ask + Set("copy", "answer") + Set("answer", "\"/quiet\"") + Run.Replace("[answer]", "[copy]")));
        Assert.Equal(1, Count(Ask + Set("answer", "answer.Trim()") + Run));
        // Both steps of a branch run, so the second one always stores a new value.
        Assert.Equal(0, Count(Ask + If("valid", Set("answer", "\"/quiet\"") + Run)));
        Assert.Equal(1, Count(Ask + If("valid", Set("answer", "\"/quiet\""), Run)));
        // One of two branches always runs. Without a new value in each of them, the old one can remain.
        string quiet = Set("answer", "\"/quiet\""), help = Set("answer", "\"/help\"");
        Assert.Equal(0, Count(Ask + If("valid", quiet, help) + Run));
        Assert.Equal(0, Count(If("valid", Ask + If("valid", quiet, If("valid", help, quiet))) + Run));
        Assert.Equal(1, Count(Ask + If("valid", quiet, If("valid", help)) + Run));
        Assert.Equal(1, Count(If("valid", quiet, help) + Ask + Run));
        Assert.Equal(1, Count(Ask + If("valid", quiet, help + Set("answer", "answer")) + Run) + Count(If("valid", quiet, Ask) + Run));
        Assert.Equal(0, Count($"<Parallel>{Ask}{Run}</Parallel>"));
        // The model hides the conditions between the steps of a flowchart. A sequence inside one is complete.
        Assert.Equal(0, Count(Ask + $"<Flowchart><FlowStep>{Run}</FlowStep></Flowchart>"));
        Assert.Equal(1, Count($"<Flowchart><FlowStep><Sequence>{Ask}{Run}</Sequence></FlowStep></Flowchart>"));
    }

    [Theory]
    [InlineData("answer = \"report\"", 0)]
    [InlineData("allowed.Contains(answer)", 0)]
    [InlineData("Not String.IsNullOrEmpty(answer)", 1)]
    [InlineData("Not String.IsNullOrWhiteSpace(answer) AndAlso allowed.Contains(answer)", 0)]
    [InlineData("answer <> \"\"", 1)]
    [InlineData("answer IsNot Nothing", 1)]
    [InlineData("answer.Length > 0", 1)]
    [InlineData("answer.Trim <> \"\"", 1)]
    [InlineData("answer.ToString <> \"\"", 1)]
    [InlineData("String.Empty <> CStr(answer).Trim()", 1)]
    [InlineData("String.IsNullOrEmpty(answer.Trim())", 1)]
    [InlineData("answer.Trim().Equals(\"\")", 1)]
    [InlineData("Len(answer) > 0", 1)]
    [InlineData("answer.Trim = \"report\"", 0)]
    [InlineData("answer = String.Concat(\"re\", \"port\")", 0)]
    [InlineData("answer.IndexOf(\"&\") < 0", 0)]
    [InlineData("copy = \"report\"", 1)]
    public void AConditionIsACheckUnlessItOnlyAsksForAnEmptyText(string condition, int count) =>
        Assert.Equal(count, Find("SUPER-AI-003", Ask + If(condition, Run)).Length);

    [Fact]
    public void ACheckOfACopyOrInAnotherPlaceCounts()
    {
        Assert.Empty(Find("SUPER-AI-003", Ask + Set("copy", "answer.Trim()") + If("allowed.Contains(copy)", Run)));
        Assert.Empty(Find("SUPER-AI-003", Ask + Set("valid", "allowed.Contains(answer)", "x:Boolean") + Run));
        Assert.Empty(Find("SUPER-AI-003", Ask + """
            <ui:InvokeWorkflowFile WorkflowFileName="Check.xaml"><ui:InvokeWorkflowFile.Arguments>
              <InArgument x:TypeArguments="x:String" x:Key="in_Answer">[answer]</InArgument></ui:InvokeWorkflowFile.Arguments></ui:InvokeWorkflowFile>
            """ + Run));
        Assert.Single(Find("SUPER-AI-003", Ask + """<ui:LogMessage Message="[answer]" />""" + Run));
    }

    // The condition of a loop is an activity and no argument.
    [Theory]
    [InlineData("While", "Not allowed.Contains(answer)", 0)]
    [InlineData("DoWhile", "Not allowed.Contains(answer)", 0)]
    [InlineData("DoWhile", "answer.Trim = \"\"", 1)]
    [InlineData("ui:InterruptibleDoWhile", "Not allowed.Contains(answer)", 0)]
    public void TheConditionOfALoopIsACheck(string loop, string condition, int count) => Assert.Equal(count, Find("SUPER-AI-003", $"""
        <{loop} DisplayName="Until it fits"><{loop}.Condition><VisualBasicValue x:TypeArguments="x:Boolean" ExpressionText="{System.Security.SecurityElement.Escape(condition)}" /></{loop}.Condition>
          <{loop}.Body><Sequence>{Ask}</Sequence></{loop}.Body></{loop}>
        """ + Run).Length);

    [Theory]
    [InlineData("""<g:CheckOutputPolicy Text="[answer]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", 0)]
    [InlineData("""<j:ValidateJsonSchema Data="[answer]" xmlns:j="clr-namespace:Super.Json.Activities" />""", 0)]
    [InlineData("""<a:ValidateDataTable DataTable="[answer]" xmlns:a="clr-namespace:Super.Activities" />""", 0)]
    [InlineData("""<ui:IsMatch Input="[answer]" />""", 0)]
    [InlineData("""<Switch x:TypeArguments="x:String" Expression="[answer]" />""", 0)]
    [InlineData("""<a:ValidateArguments xmlns:a="clr-namespace:Super.Activities"><a:ValidateArguments.Rules><InArgument x:TypeArguments="x:String" x:Key="Answer">required; values a, b</InArgument></a:ValidateArguments.Rules></a:ValidateArguments>""", 0)]
    [InlineData("""<a:ValidateArguments xmlns:a="clr-namespace:Super.Activities"><a:ValidateArguments.Rules><InArgument x:TypeArguments="x:String" x:Key="copy">required; values answer</InArgument></a:ValidateArguments.Rules></a:ValidateArguments>""", 1)]
    [InlineData("""<g:CheckOutputPolicy Text="[copy]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", 1)]
    [InlineData("""<g:CheckOutputPolicy SafeText="[valid]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", 1)]
    public void AnActivityThatChecksTheAnswerCounts(string check, int count) => Assert.Equal(count, Find("SUPER-AI-003", Ask + check + Run).Length);

    // Text from outside is not screened by a condition.
    [Theory]
    [InlineData("", "contract", 1)]
    [InlineData("", "If(contract.StartsWith(\"y\"), contract, \"\")", 1)]
    [InlineData("""<g:CheckOutputPolicy Text="[contract]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", "contract", 1)]
    [InlineData("""<g:ScreenPromptInjection Text="[contract]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", "contract", 0)]
    [InlineData("""<g:WrapUntrustedText Text="[contract]" xmlns:g="clr-namespace:Super.Guardrails.Activities" />""", "contract", 0)]
    public void OnlyAGuardrailScreensAText(string step, string prompt, int count) => Assert.Equal(count, Messages("SUPER-AI-004", Workflow($"""
        <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="contract" /></Sequence.Variables>
          <pdf:ReadPDFText DisplayName="Read" Text="[contract]" xmlns:pdf="clr-namespace:UiPath.PDF.Activities" />{step}
          <ai:GenerateChatCompletion DisplayName="Ask" Prompt="[{System.Security.SecurityElement.Escape(prompt)}]" xmlns:ai="clr-namespace:UiPath.OpenAI.IntegrationService.Activities" />
        </Sequence>
        """)).Length);

    // Two variables with one name are different variables.
    [Fact]
    public void ANameCountsInItsOwnScope()
    {
        string Scope(string activities) => $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="answer" /></Sequence.Variables>{activities}</Sequence>
            """;
        Assert.Empty(Find("SUPER-AI-003", Scope(Ask) + Scope(Run)));
        Assert.Empty(Find("SUPER-AI-003", Scope(Ask) + Run));
        Assert.Single(Find("SUPER-AI-003", Scope(Ask + Run)));
    }

    [Theory]
    [InlineData("System.Diagnostics.Process.Start(\"cmd.exe\", command)", 1)]
    [InlineData("Dim line As String = \"/c \" & command\nSystem.Diagnostics.Process.Start(\"cmd.exe\", line)", 1)]
    [InlineData("If allowed.Contains(command) Then System.Diagnostics.Process.Start(\"cmd.exe\", command)", 0)]
    [InlineData("System.Diagnostics.Process.Start(\"cmd.exe\", folder)\nresult = command.Trim()", 0)]
    [InlineData("result = command.Trim()", 0)]
    // An assignment is no comparison.
    [InlineData("Dim copy = command\nSystem.Diagnostics.Process.Start(\"cmd.exe\", command)", 1)]
    [InlineData("Dim copy As String = command\nSystem.Diagnostics.Process.Start(\"cmd.exe\", copy)", 1)]
    [InlineData("texts(0) = command : System.Diagnostics.Process.Start(\"cmd.exe\", command)", 1)]
    [InlineData("Dim valid = command = \"/quiet\"\nIf valid Then System.Diagnostics.Process.Start(\"cmd.exe\", command)", 0)]
    [InlineData("Dim valid = allowed.Contains(command)\nIf valid Then System.Diagnostics.Process.Start(\"cmd.exe\", command)", 0)]
    [InlineData("If command = \"\" Then Return\nSystem.Diagnostics.Process.Start(\"cmd.exe\", command)", 1)]
    [InlineData("Select Case command\nCase \"/a\"\nSystem.Diagnostics.Process.Start(\"cmd.exe\", command)\nEnd Select", 0)]
    // A variable counts only if the code sets it in its declaration and uses it once.
    [InlineData("Dim line = command, other = \"/quiet\"\nSystem.Diagnostics.Process.Start(\"cmd.exe\", other)", 0)]
    [InlineData("Dim line = command\nline = \"/quiet\"\nSystem.Diagnostics.Process.Start(\"cmd.exe\", line)", 0)]
    [InlineData("Dim line = \"/c \"\nline &= command\nSystem.Diagnostics.Process.Start(\"cmd.exe\", line)", 0)]
    [InlineData("command = \"/quiet\"\nSystem.Diagnostics.Process.Start(\"cmd.exe\", command)", 0)]
    // The code must set each part of a ProcessStartInfo once and start the same variable behind that, in the same block.
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\ninfo.Arguments = command\nProcess.Start(info)", 1)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\", command)\nIf folder Is Nothing Then Process.Start(info)", 1)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nIf folder Is Nothing Then info.Arguments = command\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nProcess.Start(info)\ninfo.Arguments = command", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nIf folder Is Nothing Then\ninfo.Arguments = command\nElse\nProcess.Start(info)\nEnd If", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nIf folder Is Nothing Then\ninfo.Arguments = command\nReturn\nEnd If\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nDim never = Sub()\ninfo.Arguments = command\nEnd Sub\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nDim never = Sub() info.Arguments = command\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\")\nIf info.Arguments = command Then Process.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"cmd.exe\", command)\ninfo.Arguments = \"/quiet\"\nProcess.Start(info)", 0)]
    [InlineData("Dim first As New ProcessStartInfo(\"cmd.exe\"), second As New ProcessStartInfo(\"convert.exe\")\nfirst.Arguments = command\nProcess.Start(second)", 0)]
    public void CodeCountsOnlyWhereItPassesTheAnswerOn(string code, int count) => Assert.Equal(count, InCode("VBNet", code));

    [Theory]
    [InlineData("var line = \"/quiet\"; if (folder == null) { line = command; } else { System.Diagnostics.Process.Start(\"convert.exe\", line); }", 0)]
    [InlineData("var line = command; if (folder == null) line = \"/quiet\"; System.Diagnostics.Process.Start(\"cmd.exe\", line);", 0)]
    [InlineData("Clean(ref command); System.Diagnostics.Process.Start(\"cmd.exe\", command);", 0)]
    [InlineData("var copy = command; System.Diagnostics.Process.Start(\"cmd.exe\", copy);", 1)]
    [InlineData("var copy = command; System.Diagnostics.Process.Start(\"cmd.exe\", command);", 1)]
    [InlineData("if (command is not null) System.Diagnostics.Process.Start(\"cmd.exe\", command);", 1)]
    [InlineData("if (command.Trim() != \"\") System.Diagnostics.Process.Start(\"cmd.exe\", command);", 1)]
    [InlineData("if (allowed.Contains(command)) System.Diagnostics.Process.Start(\"cmd.exe\", command);", 0)]
    [InlineData("switch (command) { case \"/a\": System.Diagnostics.Process.Start(\"cmd.exe\", command); break; }", 0)]
    [InlineData("System.Diagnostics.Process.Start(\"cmd.exe\", command switch { \"a\" => \"/a\", _ => \"/b\" });", 0)]
    // The code must give a value to the variable that it starts. A ProcessStartInfo is not followed into another variable.
    [InlineData("using var process = new Process { StartInfo = new ProcessStartInfo(\"cmd.exe\") { Arguments = command } }; process.Start();", 1)]
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\") { Arguments = command }; using var process = new Process { StartInfo = info }; process.Start();", 0)]
    [InlineData("using (var process = new Process { StartInfo = { FileName = \"cmd.exe\", Arguments = command } }) { if (folder == null) { process.Start(); } }", 1)]
    [InlineData("Process.Start(new ProcessStartInfo(\"convert.exe\", \"/quiet\")); Process.Start(new ProcessStartInfo(\"cmd.exe\", command));", 1)]
    // The code may never run a function that sets the value.
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\"); Action never = () => { info.Arguments = command; }; Process.Start(info);", 0)]
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\"); Action never = () => info.Arguments = command; Process.Start(info);", 0)]
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\"); void Never() { info = new ProcessStartInfo(\"cmd.exe\", command); } Process.Start(info);", 0)]
    [InlineData("var info = new ProcessStartInfo(\"cmd.exe\"); Action never = () => info = new ProcessStartInfo(\"cmd.exe\", command); Process.Start(info);", 0)]
    [InlineData("var task = new Task(() => { var info = new ProcessStartInfo(\"cmd.exe\", command); Console.WriteLine(info.FileName); }); task.Start();", 0)]
    [InlineData("var info = new ProcessStartInfo { Arguments = command }; using var process = new Process(); process.StartInfo.FileName = \"convert.exe\"; process.Start();", 0)]
    public void CSharpCodeCountsOnlyWhereItPassesTheAnswerOn(string code, int count) => Assert.Equal(count, InCode("CSharp", code));

    private static int InCode(string language, string code) => Find("SUPER-AI-003", Ask + $"""
        <ui:InvokeCode DisplayName="Code" Language="{language}" Code="{System.Security.SecurityElement.Escape(code).Replace("\n", "&#xA;")}"><ui:InvokeCode.Arguments>
          <InArgument x:TypeArguments="x:String" x:Key="command">[answer]</InArgument><InArgument x:TypeArguments="x:String" x:Key="folder">[copy]</InArgument>
        </ui:InvokeCode.Arguments></ui:InvokeCode>
        """).Length;

    // A copy of a copy must not exhaust the stack or the patience of the user.
    [Fact]
    public void ALongChainOfCopiesEnds()
    {
        string chain = string.Concat(Enumerable.Repeat(Set("answer", "answer & \".\""), 3000));
        Assert.Empty(Find("SUPER-AI-003", Ask + chain + Run));
        Assert.Single(Find("SUPER-AI-003", Ask + string.Concat(Enumerable.Repeat(Set("answer", "answer & \".\""), 100)) + Run));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1/responses", true)]
    [InlineData("https://contoso.openai.azure.com/openai/v1/responses", true)]
    [InlineData("https://api.openai.com.contoso.com/v1", false)]
    [InlineData("https://orders.contoso.com/?host=api.openai.com", false)]
    [InlineData("[&quot;https://api.openai.com/v1/&quot; &amp; copy]", true)]
    [InlineData("[&quot;https://&quot; &amp; copy]", false)]
    [InlineData("[String.Format(&quot;https://api.openai.com/v1/{0}&quot;, copy)]", true)]
    [InlineData("[If(valid, &quot;https://api.openai.com/v1/responses&quot;, copy)]", true)]
    [InlineData("[If(copy = &quot;https://api.openai.com&quot;, &quot;https://orders.contoso.com&quot;, &quot;https://archive.contoso.com&quot;)]", false)]
    [InlineData("[addresses(&quot;https://api.openai.com&quot;)]", false)]
    public void ARequestIsAnAiStepIfItsHostIsListed(string address, bool found) => Assert.Equal(found ? 1 : 0, Find("SUPER-AI-003", $"""
        <ui:HttpClient DisplayName="Call" EndPoint="{address}"><ui:HttpClient.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ui:HttpClient.Result></ui:HttpClient>
        """ + Run).Length);

    [Fact]
    public void AnAddressInAVariableIsRead() => Assert.Single(Find("SUPER-AI-003", Set("copy", "\"https://api.openai.com/v1/responses\"") + """
        <ui:HttpClient DisplayName="Call" EndPoint="[copy]"><ui:HttpClient.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ui:HttpClient.Result></ui:HttpClient>
        """ + Run));

    [Fact]
    public void OnlyAnAddressThatReachesTheRequestCounts()
    {
        const string Model = "\"https://api.openai.com/v1/responses\"", Orders = "\"https://orders.contoso.com\"";
        const string Call = """
            <ui:HttpClient DisplayName="Call" EndPoint="[copy]"><ui:HttpClient.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ui:HttpClient.Result></ui:HttpClient>
            """;
        Assert.Empty(Find("SUPER-AI-003", Set("copy", Model) + Set("copy", Orders) + Call + Run));
        Assert.Empty(Find("SUPER-AI-003", Set("copy", Orders) + Call + Run + Set("copy", Model)));
        Assert.Single(Find("SUPER-AI-003", Set("copy", Model) + If("valid", Set("copy", Orders)) + Call + Run));
        Assert.Empty(Find("SUPER-AI-003", If("valid", Set("copy", Model) + Run, Set("copy", Orders) + Call + Run)));
    }

    // Integration Service hides the connector in the design of its one activity.
    [Theory]
    [InlineData("uipath-openai-openai", 1)]
    [InlineData("uipath-salesforce-sfdc", 0)]
    public void AConnectorIsAnAiStepIfItIsListed(string connector, int count)
    {
        using var packed = new MemoryStream();
        using (var zip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Compress))
            JsonSerializer.Serialize(zip, new { ConnectorKey = connector });
        Assert.Equal(count, Find("SUPER-AI-003", $"""
            <is:ConnectorActivity Configuration="{Convert.ToBase64String(packed.ToArray())}" xmlns:is="clr-namespace:UiPath.IntegrationService.Activities.Runtime.Activities">
              <is:ConnectorActivity.Arguments><OutArgument x:TypeArguments="x:String" x:Key="text">[answer]</OutArgument></is:ConnectorActivity.Arguments></is:ConnectorActivity>
            """ + Run).Length);
    }

    private static string[] Server(string attributes, string arguments, string? allowed = null) => Find("SUPER-AI-005", $"""
        <mcp:McpClientScope DisplayName="Server" {attributes} Arguments="[{System.Security.SecurityElement.Escape(arguments)}]" xmlns:mcp="clr-namespace:Super.Mcp.Activities" />
        """, ("AllowedMcpServers", allowed));

    [Fact]
    public void AnMcpServerIsComparedWithTheListOfThePolicy()
    {
        const string List = """
            {"servers":[{"command":"npx","arguments":["-y","orders-server@1.2.3","*"]},{"command":"dotnet","arguments":["C:\\Tools\\Order.dll"]},{"url":"https://mcp.contoso.com/mcp"}]}
            """;
        const string Pinned = """New String() {"-y", "orders-server@1.2.3"}""";
        Assert.Empty(Server("Command=\"npx\"", Pinned));
        Assert.Empty(Server("Command=\"npx\"", Pinned, " "));
        Assert.Empty(Server("Command=\"npx\"", Pinned, List));
        Assert.Empty(Server("Command=\"npx\"", """{"-y", "orders-server@1.2.3", "--verbose", copy}""", List));
        Assert.Empty(Server("Command=\"npx\"", """{"-y", copy}""", List));
        Assert.Empty(Server("Command=\"[copy]\"", Pinned, List));
        Assert.Equal(["\"Server\": starts an MCP server with npx and arguments that are not in AllowedMcpServers."],
            Server("Command=\"npx\"", """{"-y", "other-server@1.2.3"}""", List));
        Assert.Single(Server("Command=\"dotnet\"", """{"C:\Tools\Order.dll", "--debug"}""", List));
        Assert.Empty(Server("Transport=\"StreamableHttp\" Url=\"https://MCP.contoso.com/mcp\"", "Nothing", List));
        Assert.Equal(["\"Server\": connects to an MCP server at mcp.contoso.com that is not in AllowedMcpServers."],
            Server("Transport=\"StreamableHttp\" Url=\"https://mcp.contoso.com/other?key=1\"", "Nothing", List));
        foreach (string damaged in new[] { "npx", "{}", "{\"servers\":[{\"command\":\"npx\",\"name\":\"x\"}]}" })
            Assert.Equal(["\"Server\": the server was not compared, because AllowedMcpServers is not a valid list."], Server("Command=\"npx\"", Pinned, damaged));
    }

    [Theory]
    [InlineData("npx", "{\"-y\", \"orders-server\"}", 1)]
    [InlineData("C:\\nodejs\\NPX.cmd", "{\"-y\", \"orders-server@latest\"}", 1)]
    [InlineData("cmd", "{\"/c\", \"npx\", \"-y\", \"orders-server\"}", 1)]
    [InlineData("dnx", "{\"My.Server\", \"--version\", copy, \"--yes\"}", 0)]
    [InlineData("dnx", "{\"My.Server\", copy, \"--yes\"}", 0)]
    [InlineData("dotnet", "{\"tool\", \"exec\", \"My.Server\", \"--version\", copy}", 0)]
    [InlineData("dnx", "{\"My.Server\", \"--yes\"}", 1)]
    [InlineData("npx", "{\"--unknown\", \"orders-server\"}", 0)]
    [InlineData("npx", "{copy, \"orders-server\"}", 0)]
    [InlineData("npx", "copy.Split(\" \"c)", 0)]
    [InlineData("npx", "commands({\"-y\", \"orders-server\"})", 0)]
    public void OnlyAKnownPackageWithoutAVersionIsReported(string command, string arguments, int count) =>
        Assert.Equal(count, Server($"Command=\"{command}\"", arguments).Length);

    [Theory]
    [InlineData("claude", "-p Test --permission-mode bypassPermissions", "Claude Code", "--permission-mode bypassPermissions")]
    [InlineData("codex.exe", "exec --yolo Test", "Codex", "--yolo")]
    [InlineData("codex", "exec -s danger-full-access Test", "Codex", "-s danger-full-access")]
    [InlineData("gemini", "-p Test -y", "Gemini CLI", "-y")]
    [InlineData("copilot", "-p Test --allow-all", "GitHub Copilot CLI", "--allow-all")]
    [InlineData("cursor-agent", "-p --force Test", "Cursor CLI", "--force")]
    [InlineData("powershell", "-Command &quot;claude -p 'Fix the build' --dangerously-skip-permissions&quot;", "Claude Code", "--dangerously-skip-permissions")]
    [InlineData("claude", "-p Test --allow-dangerously-skip-permissions", null, null)]
    [InlineData("claude", "-p Test --permission-mode plan", null, null)]
    [InlineData("codex", "exec --sandbox workspace-write Test", null, null)]
    [InlineData("copilot", "-p Test --allow-all-paths-of-the-task", null, null)]
    [InlineData("C:\\claude\\convert.exe", "--dangerously-skip-permissions", null, null)]
    [InlineData("claude-report.exe", "--dangerously-skip-permissions", null, null)]
    public void AnAgentIsReportedWithTheOptionThatRemovesItsQuestions(string program, string arguments, string? agent, string? option) => Assert.Equal(
        agent is null ? [] : [$"\"Agent\": starts {agent} with {option}, so it acts without asking. No annotation gives the reason."],
        Find("SUPER-AI-006", $"""<ui:StartProcess DisplayName="Agent" FileName="{program}" Arguments="{arguments}" />"""));

    [Fact]
    public void AnOptionInAConstantVariableIsRead() => Assert.Single(Find("SUPER-AI-006",
        Set("copy", "\"-p Test --dangerously-skip-permissions\"") + """<ui:StartProcess FileName="claude" Arguments="[copy]" />"""));

    [Fact]
    public void OnlyOptionsThatReachTheAgentCount()
    {
        const string Free = "\"-p Test --dangerously-skip-permissions\"", Asking = "\"-p Test\"";
        const string Start = """<ui:StartProcess FileName="claude" Arguments="[copy]" />""";
        Assert.Empty(Find("SUPER-AI-006", Set("copy", Free) + Set("copy", Asking) + Start));
        Assert.Empty(Find("SUPER-AI-006", Set("copy", Asking) + Start + Set("copy", Free)));
        Assert.Empty(Find("SUPER-AI-006", Set("copy", Free) + """<ui:InvokeWorkflowFile Result="[copy]"><ui:InvokeWorkflowFile.Arguments><OutArgument x:TypeArguments="x:String" x:Key="out">[copy]</OutArgument></ui:InvokeWorkflowFile.Arguments></ui:InvokeWorkflowFile>""" + Start));
        Assert.Single(Find("SUPER-AI-006", Set("copy", Asking) + If("valid", Set("copy", Free)) + Start));
        // Only one branch runs.
        Assert.Empty(Find("SUPER-AI-006", Set("copy", Asking) + If("valid", Set("copy", Free), Start)));
        Assert.Single(Find("SUPER-AI-006", Set("copy", Asking) + If("valid", Set("copy", Free) + Start)));
        Assert.Empty(Find("SUPER-AI-006", Set("copy", Asking) + $"""
            <Switch x:TypeArguments="x:Int32" Expression="[number]"><Sequence x:Key="1">{Set("copy", Free)}</Sequence><Switch.Default>{Start}</Switch.Default></Switch>
            """));
        Assert.Single(Find("SUPER-AI-006", $"<Flowchart><FlowStep>{Set("copy", Free)}</FlowStep><FlowStep>{Start}</FlowStep></Flowchart>"));
        // A default counts until a step replaces it, and another scope has another variable.
        string Scope(string activities) => $"""
            <Sequence><Sequence.Variables><Variable x:TypeArguments="x:String" Name="copy" Default="--yolo --dangerously-skip-permissions" /></Sequence.Variables>{activities}</Sequence>
            """;
        Assert.Single(Find("SUPER-AI-006", Scope(Start)));
        Assert.Empty(Find("SUPER-AI-006", Scope(Set("copy", Asking) + Start)));
        Assert.Empty(Find("SUPER-AI-006", Scope(If("valid", Set("copy", Asking), Set("copy", "\"-p Review\"")) + Start)));
        Assert.Empty(Find("SUPER-AI-006", Scope("") + Start));
    }

    // Each branch can have a program with its own arguments. Every pair is possible only if one of the two is certain.
    [Fact]
    public void TheArgumentsOfAnotherProgramDoNotCount()
    {
        string agent = Set("answer", "\"claude\""), other = Set("answer", "\"notepad.exe\"");
        string free = Set("copy", "\"--dangerously-skip-permissions\""), asking = Set("copy", "\"-p Test\"");
        const string Unknown = """<ui:InvokeWorkflowFile><ui:InvokeWorkflowFile.Arguments><OutArgument x:TypeArguments="x:String" x:Key="out">[answer]</OutArgument></ui:InvokeWorkflowFile.Arguments></ui:InvokeWorkflowFile>""";
        int Count(string before, string then, string otherwise) =>
            Find("SUPER-AI-006", before + If("valid", then, otherwise) + """<ui:StartProcess FileName="[answer]" Arguments="[copy]" />""").Length;
        Assert.Equal(0, Count("", agent + asking, other + free));
        Assert.Equal(0, Count("", agent, other + free));
        Assert.Equal(0, Count("", agent + asking, Unknown + free));
        Assert.Equal(0, Count("", agent + asking, Set("answer", "in_Program") + free));
        // Both branches copy the same variable, but not the same value.
        string start = Set("tool", "\"claude\"") + agent, copied = Set("answer", "tool"), replaced = Set("tool", "\"notepad.exe\"") + copied;
        Assert.Equal(0, Count(start, copied + asking, replaced + free));
        Assert.Equal(0, Count(start, replaced + free, copied + asking));
        Assert.Equal(1, Count(free, agent, other));
        Assert.Equal(1, Count(agent, asking, free));
    }

    [Theory]
    [InlineData("claude", "-p &quot;Never run claude --dangerously-skip-permissions here&quot;", 0)]
    [InlineData("claude", "-p &quot;Never run gemini --yolo here&quot;", 0)]
    [InlineData("&quot;C:\\Program Files\\claude.exe&quot;", "-p &quot;Never use --dangerously-skip-permissions here&quot;", 0)]
    [InlineData("&quot;C:\\Program Files\\claude.exe&quot;", "-p &quot;Fix the build&quot; --dangerously-skip-permissions", 1)]
    // Only a shell or a package launcher runs a command that stands in its arguments.
    [InlineData("notepad.exe", "claude --dangerously-skip-permissions", 0)]
    [InlineData("convert.exe", "/quiet &amp; claude --dangerously-skip-permissions", 0)]
    [InlineData("git", "commit -m &quot;claude --dangerously-skip-permissions&quot;", 0)]
    [InlineData("cmd", "/c &quot;claude -p Test --dangerously-skip-permissions&quot;", 1)]
    [InlineData("C:\\Windows\\System32\\cmd.exe", "/d /C cd C:\\Work &amp;&amp; claude -p Test --dangerously-skip-permissions", 1)]
    [InlineData("cmd", "/c echo claude --dangerously-skip-permissions", 0)]
    [InlineData("cmd", "/c powershell -NoProfile -Command &quot;claude -p Test --dangerously-skip-permissions&quot;", 1)]
    [InlineData("pwsh", "-File Report.ps1 claude --dangerously-skip-permissions", 0)]
    [InlineData("bash", "-c &quot;claude -p 'Run gemini'; gemini -p 'Never codex --yolo' --yolo&quot;", 1)]
    [InlineData("npx", "-y @anthropic-ai/claude-code@2.1.0 -p Test --dangerously-skip-permissions", 1)]
    [InlineData("npm", "exec --yes -- @openai/codex exec --yolo Test", 1)]
    [InlineData("npm", "run codex --yolo", 0)]
    [InlineData("npx", "cowsay claude --dangerously-skip-permissions", 0)]
    // The value of an option is no command. An unknown option could have one.
    [InlineData("npx", "--package @anthropic-ai/claude-code@2.1.0 echo --dangerously-skip-permissions", 0)]
    [InlineData("npx", "-p @anthropic-ai/claude-code@2.1.0 claude -p Test --dangerously-skip-permissions", 1)]
    [InlineData("npm", "--prefix app exec --package=@openai/codex -- codex exec --yolo Test", 1)]
    [InlineData("npm", "--prefix app run exec codex --yolo", 0)]
    [InlineData("npx", "--unknown claude --dangerously-skip-permissions", 0)]
    [InlineData("powershell", "-NoProfile -ExecutionPolicy Bypass -Command claude -p Test --dangerously-skip-permissions", 1)]
    [InlineData("pwsh", "-File Report.ps1 -Command &quot;claude --dangerously-skip-permissions&quot;", 0)]
    [InlineData("bash", "-eo pipefail -c &quot;claude -p Test --dangerously-skip-permissions&quot;", 1)]
    [InlineData("bash", "build.sh -c &quot;claude --dangerously-skip-permissions&quot;", 0)]
    [InlineData("bash", "/opt/build.sh -c &quot;claude --dangerously-skip-permissions&quot;", 0)]
    [InlineData("pwsh", "/opt/report.ps1 -Command &quot;claude --dangerously-skip-permissions&quot;", 0)]
    [InlineData("cmd", "/v:on /c claude -p Test --dangerously-skip-permissions", 1)]
    // npm keeps the options in front of "--" for itself, and bash runs only the next word.
    [InlineData("npm", "exec @openai/codex exec --yolo Test", 0)]
    [InlineData("npm", "exec @google/gemini-cli -y -- -p Test", 0)]
    [InlineData("npm", "x --yes @openai/codex -- exec --yolo Test", 1)]
    [InlineData("bash", "-c claude --dangerously-skip-permissions", 0)]
    [InlineData("bash", "-c &quot;echo Test&quot; &amp;&amp; claude --dangerously-skip-permissions", 0)]
    [InlineData("bash", "-c &quot;claude --dangerously-skip-permissions -p Test&quot; build", 1)]
    public void OnlyTheProgramThatStartsCounts(string program, string arguments, int count) =>
        Assert.Equal(count, Find("SUPER-AI-006", $"""<ui:StartProcess FileName="{program}" Arguments="{arguments}" />""").Length);

    [Theory]
    [InlineData("claude -p Test --dangerously-skip-permissions", 1)]
    [InlineData("Write-Output 'claude --dangerously-skip-permissions'", 0)]
    [InlineData("Write-Output claude --dangerously-skip-permissions", 0)]
    [InlineData("# claude --dangerously-skip-permissions\nGet-Date", 0)]
    [InlineData("<# claude --dangerously-skip-permissions #> Get-Date", 0)]
    [InlineData("Set-Location C:\\Work\nif ($ready) { $result = claude -p Test --dangerously-skip-permissions | Out-String }", 1)]
    [InlineData("& \"C:\\Program Files\\claude.exe\" -p \"Say `\"no`\"\" `\n  --dangerously-skip-permissions", 1)]
    [InlineData("$prompt = @\"\nclaude --dangerously-skip-permissions\n\"@\nclaude -p $prompt", 0)]
    [InlineData("claude -p @'\nIt's \"done\"\n'@ --dangerously-skip-permissions", 1)]
    public void OnlyACommandOfAScriptCounts(string script, int count) => Assert.Equal(count,
        Find("SUPER-AI-006", $"""<ui:InvokePowerShell x:TypeArguments="x:Object" CommandText="{System.Security.SecurityElement.Escape(script).Replace("\n", "&#xA;")}" />""").Length);

    [Theory]
    [InlineData("Process.Start(\"gemini\", \"-p Review\")\nProcess.Start(\"npx\", \"-y prettier\")", 0)]
    [InlineData("Process.Start(\"cursor-agent\", \"-p Review\") : Process.Start(\"git\", \"push -f\")", 0)]
    [InlineData("Process.Start(\"npx\", \"-y prettier\")\nProcess.Start(\"gemini\", \"-p Review -y\")", 1)]
    [InlineData("Process.Start(\"notepad.exe\", \"claude --dangerously-skip-permissions\")", 0)]
    [InlineData("Console.WriteLine(\"claude --dangerously-skip-permissions\")\nProcess.Start(\"notepad.exe\")", 0)]
    [InlineData("Shell(\"claude --dangerously-skip-permissions\")", 1)]
    [InlineData("Shell(\"notepad.exe claude --dangerously-skip-permissions\")", 0)]
    [InlineData("shell.AddScript(\"claude -p 'Fix the build' --dangerously-skip-permissions\")", 1)]
    [InlineData("Dim options = \"--dangerously-skip-permissions\"\nProcess.Start(\"claude\", \"-p Test \" & options)", 1)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\")\ninfo.Arguments = \"--dangerously-skip-permissions\"\nProcess.Start(info)", 1)]
    [InlineData("With process.StartInfo\n.FileName = \"claude\"\n.Arguments = \"--dangerously-skip-permissions\"\nEnd With\nprocess.Start()", 1)]
    [InlineData("process.StartInfo.Arguments = \"--dangerously-skip-permissions\"\nprocess.StartInfo.FileName = \"claude\"\nprocess.Start", 1)]
    [InlineData("dialog.FileName = \"claude --dangerously-skip-permissions\"", 0)]
    [InlineData("Dim process As New Process() With {.StartInfo = New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")}\nprocess.Start()", 1)]
    [InlineData("Dim process As New Process\nprocess.StartInfo = New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")\nprocess.Start()", 1)]
    [InlineData("Process.Start(If(ready, \"claude\", \"notepad.exe\"), If(ready, \"-p Test\", \"--dangerously-skip-permissions\"))", 0)]
    // Both parts must belong to the process that starts.
    [InlineData("first.StartInfo.Arguments = \"--dangerously-skip-permissions\"\nsecond.StartInfo.FileName = \"claude\"\nsecond.Start()", 0)]
    [InlineData("process.StartInfo.FileName = \"claude\"\nprocess.StartInfo = New ProcessStartInfo With {.Arguments = \"--dangerously-skip-permissions\"}\nprocess.Start()", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")\nprocess.StartInfo.UseShellExecute = False\nprocess.Start()", 0)]
    // Not followed: a text or a part that the code sets twice or only in a branch. ArgumentList and named arguments are not read.
    [InlineData("Dim info As New ProcessStartInfo\nIf ready Then info.FileName = \"claude\"\nIf Not ready Then info.Arguments = \"--dangerously-skip-permissions\"\nProcess.Start(info)", 0)]
    [InlineData("With process.StartInfo\nIf ready Then .FileName = \"claude\"\nIf Not ready Then .Arguments = \"--dangerously-skip-permissions\"\nEnd With\nprocess.Start()", 0)]
    [InlineData("Dim info As ProcessStartInfo\nIf ready Then x = 1 : info = New ProcessStartInfo With {\n.FileName = \"claude\"}\nIf Not ready Then info.Arguments = \"--dangerously-skip-permissions\"\nProcess.Start(info)", 0)]
    [InlineData("Process.Start(fileName:=\"claude\", arguments:=\"--dangerously-skip-permissions\")", 0)]
    [InlineData("Dim options = \"--dangerously-skip-permissions\"\nIf ready Then options = \"-p Test\"\nProcess.Start(\"claude\", options)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")\ninfo.Arguments = \"-p Test\"\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")\ninfo.FileName = \"notepad.exe\"\nProcess.Start(info)", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")\nProcess.Start(info)\ninfo.Arguments = \"-p Test\"", 0)]
    [InlineData("Dim info As New ProcessStartInfo(\"claude\")\ninfo.ArgumentList.Add(\"--dangerously-skip-permissions\")\nProcess.Start(info)", 0)]
    public void OnlyTheCommandLinesOfCodeCount(string code, int count) => Assert.Equal(count, AgentsInCode("VBNet", code));

    [Theory]
    [InlineData("Process.Start(new ProcessStartInfo { FileName = \"claude\", Arguments = \"--dangerously-skip-permissions\" });", 1)]
    [InlineData("ProcessStartInfo info = new(\"claude\"); info.Arguments += \"--dangerously-skip-permissions\"; Process.Start(info);", 1)]
    [InlineData("var process = new Process { StartInfo = { FileName = \"claude\", Arguments = \"--dangerously-skip-permissions\" } }; process.Start();", 1)]
    [InlineData("const string tool = \"claude\"; Process.Start(tool, $\"-p {task} --dangerously-skip-permissions\");", 1)]
    [InlineData("var note = new { Arguments = \"--dangerously-skip-permissions\" }; Process.Start(new ProcessStartInfo(\"claude\"));", 0)]
    [InlineData("var process = new Process { StartInfo = new ProcessStartInfo { FileName = \"claude\", Arguments = \"--dangerously-skip-permissions\" } }; process.Start();", 1)]
    // Another object starts, or the variable has another value by then.
    [InlineData("var info = new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\"); var timer = new System.Diagnostics.Stopwatch(); timer.Start();", 0)]
    [InlineData("var timer = new System.Diagnostics.Stopwatch(); queue.Add(new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\")); timer.Start();", 0)]
    [InlineData("var info = new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\"); info = new ProcessStartInfo(); Process.Start(info);", 0)]
    [InlineData("var info = new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\"); Restrict(info); Process.Start(info);", 0)]
    [InlineData("var info = new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\"); info.Arguments = \"-p Test\"; Process.Start(info); info = null;", 0)]
    [InlineData("var process = new Process(); var info = process.StartInfo; process.StartInfo.FileName = \"claude\"; process.StartInfo.Arguments = \"--dangerously-skip-permissions\"; info.Arguments = \"-p Test\"; process.Start();", 0)]
    [InlineData("var info = new ProcessStartInfo(\"claude\", \"--dangerously-skip-permissions\"); foreach (ProcessStartInfo item in queue) Process.Start(item);", 0)]
    // Each part reaches a start, but not the same one.
    [InlineData("var info = new ProcessStartInfo(); if (ready) { info.Arguments = \"--dangerously-skip-permissions\"; Process.Start(info); return; } info.FileName = \"claude\"; Process.Start(info);", 0)]
    // Empty brackets set nothing.
    [InlineData("var info = new ProcessStartInfo() { FileName = \"claude\", Arguments = \"--dangerously-skip-permissions\" }; Process.Start(info);", 1)]
    [InlineData("var info = new ProcessStartInfo(); info.FileName = \"claude\"; info.Arguments = \"--dangerously-skip-permissions\"; Process.Start(info);", 1)]
    public void OnlyTheCommandLinesOfCSharpCodeCount(string code, int count) => Assert.Equal(count, AgentsInCode("CSharp", code));

    private static int AgentsInCode(string language, string code) => Find("SUPER-AI-006",
        $"""<ui:InvokeCode Language="{language}" Code="{System.Security.SecurityElement.Escape(code).Replace("\n", "&#xA;")}" />""").Length;

    [Fact]
    public void ALongChainOfVariablesInCodeEnds()
    {
        string code = "Dim a0 = command\n" + string.Concat(Enumerable.Range(1, 1500).Select(i => $"Dim a{i} = a{i - 1}\n")) + "Process.Start(\"claude\", a1500)";
        Assert.Equal(1, InCode("VBNet", code));
        Assert.Equal(0, AgentsInCode("VBNet", code.Replace("= command", "= \"--dangerously-skip-permissions\"")));
    }

    [Theory]
    [InlineData("valid", 1)]
    [InlineData("True", 1)]
    [InlineData("answer <> \"done\"", 1)]
    [InlineData("answer <> \"done\" AndAlso number > 0", 0)]
    [InlineData("rows.Count > 0", 0)]
    [InlineData("Now < in_Deadline", 0)]
    public void ALoopWithACountOrATimeInItsConditionHasALimit(string condition, int count) => Assert.Equal(count, Find("SUPER-AI-007", $"""
        <While DisplayName="Loop"><While.Condition><VisualBasicValue x:TypeArguments="x:Boolean" ExpressionText="{System.Security.SecurityElement.Escape(condition)}" /></While.Condition>
          <While.Body><Sequence>{Ask}</Sequence></While.Body></While>
        """).Length);

    [Theory]
    [InlineData("no file")]
    [InlineData("damaged file")]
    [InlineData("large file")]
    [InlineData("two activities with one ID")]
    [InlineData("another activity as the condition")]
    public void AFindingSaysIfTheConditionCannotBeRead(string reason)
    {
        const string Unknown = "\"Ask\": runs in the loop \"Loop\". The rule cannot read the condition of the loop. Check that it limits the calls.";
        string folder = Directory.CreateTempSubdirectory("super-ai-rules-").FullName, file = Path.Combine(folder, "Main.xaml");
        try
        {
            string condition = reason == "another activity as the condition" ? "<ui:IsMatch Input=\"[answer]\" />"
                : "<VisualBasicValue x:TypeArguments=\"x:Boolean\" ExpressionText=\"number &lt; 3\" />";
            var workflow = Workflow(Body($"""<While DisplayName="Loop"><While.Condition>{condition}</While.Condition><While.Body>{Ask}</While.Body></While>"""), folder);
            string saved = File.ReadAllText(file);
            if (reason == "no file") File.Delete(file);
            else if (reason == "damaged file") File.WriteAllText(file, saved[..^20]);
            else if (reason == "two activities with one ID") File.WriteAllText(file, saved.Replace("Sequence_2", "While_3"));
            else if (reason == "large file") using (var stream = File.OpenWrite(file)) stream.SetLength(WorkflowFile.MaxBytes + 1L);
            Assert.Equal([Unknown], Messages("SUPER-AI-007", workflow));
            if (reason != "another activity as the condition")
            {
                File.WriteAllText(file, saved);
                Assert.Empty(Messages("SUPER-AI-007", workflow));
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
        Assert.Equal([Unknown], Messages("SUPER-AI-007", Workflow(Body($"""<While DisplayName="Loop" Condition="[number &lt; 3]">{Ask}</While>"""))));
    }

    [Theory]
    [InlineData("<While.Condition><Literal x:TypeArguments=\"x:Boolean\" Value=\"True\" /></While.Condition>")]
    [InlineData("<While.Condition><Literal x:TypeArguments=\"x:Boolean\">True</Literal></While.Condition>")]
    public void AConditionThatIsAlwaysTrueIsNoLimit(string condition) =>
        Assert.Equal(["\"Ask\": runs in the loop \"Loop\", which has no limit on calls, time or AI budget."],
            Find("SUPER-AI-007", $"""<While DisplayName="Loop">{condition}<While.Body>{Ask}</While.Body></While>"""));

    [Fact]
    public void TheLimitMustBelongToTheLoop()
    {
        string Loop(string body, string attributes = "") => $"""
            <ui:InterruptibleWhile DisplayName="Loop" Condition="[valid]" {attributes}><ui:InterruptibleWhile.Body><Sequence>{body}</Sequence></ui:InterruptibleWhile.Body></ui:InterruptibleWhile>
            """;
        string Timed(string body) => $"<ui:TimeoutScope><ui:TimeoutScope.Body>{body}</ui:TimeoutScope.Body></ui:TimeoutScope>";
        int Count(string activities) => Find("SUPER-AI-007", activities).Length;
        Assert.Equal(["\"Ask\": runs in the loop \"Loop\", which has no limit on calls, time or AI budget."], Find("SUPER-AI-007", Loop(Ask)));
        Assert.Equal(0, Count(Loop(Ask, "MaxIterations=\"5\"")));
        Assert.Equal(0, Count(Loop(Ask, "MaxIterations=\"[number]\"")));
        Assert.Equal(1, Count(Loop(Ask, "MaxIterations=\"-1\"")));
        Assert.Equal(1, Count(Loop(Loop(Ask, "MaxIterations=\"5\""))));
        Assert.Equal(0, Count(Timed(Loop(Ask))));
        Assert.Equal(1, Count(Loop(Timed(Ask))));
        Assert.Equal(0, Count(Loop(Ask + If("number > 5", "<ui:Break />"))));
        // Assign does not tell the type of its value. The variable does.
        Assert.Equal(0, Count(Loop(Ask + Set("valid", "number < 5", "x:Boolean"))));
        Assert.Equal(1, Count(Loop(Ask + Set("number", "number + 1", "x:Int32"))));
        // The condition of the inner loop starts again in each round. A check of the budget counts for both.
        string Counting(string body) => Loop(body).Replace("[valid]", "[number &lt; 3]");
        Assert.Equal(1, Count(Loop(Counting(Ask))));
        Assert.Equal(0, Count(Counting(Ask)));
        Assert.Equal(0, Count(Loop(Loop("<gov:GetAiUsageSummary xmlns:gov=\"clr-namespace:Super.Governance.Activities\" />" + Ask))));
        // What Comment Out holds never runs.
        string Off(string body) => $"<ui:CommentOut><ui:CommentOut.Body>{body}</ui:CommentOut.Body></ui:CommentOut>";
        Assert.Equal(1, Count(Loop(Ask + Off("<gov:GetAiUsageSummary xmlns:gov=\"clr-namespace:Super.Governance.Activities\" />"))));
        Assert.Equal(1, Count(Loop(Ask + Off(If("number > 5", "<ui:Break />")))));
        Assert.Equal(0, Count($"<ui:CommentOut><ui:CommentOut.Body>{Loop(Ask)}</ui:CommentOut.Body></ui:CommentOut>"));
        Assert.Equal(0, Count(Ask));
    }

    // tools/siem/check.py looks the pinned types up in the archives of UiPath.
    [Fact]
    public void EverySourceOfUntrustedTextIsInAPinnedPackage()
    {
        using var pins = JsonDocument.Parse(AiUsageData.Read("packages.json"));
        var pinned = pins.RootElement.EnumerateArray().SelectMany(item => item.GetProperty("types").EnumerateObject()).Select(item => item.Name).ToHashSet();
        Assert.Empty(UntrustedAiInput.Sources.Keys.Concat(UntrustedAiInput.Readers).Except(pinned));
    }
}
