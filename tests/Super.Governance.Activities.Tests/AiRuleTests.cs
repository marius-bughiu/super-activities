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

    private static string[] Find(string id, string activities, params (string, string?)[] parameters) => Messages(id, Workflow($"""
        <Sequence DisplayName="Body"><Sequence.Variables>
          <Variable x:TypeArguments="x:String" Name="answer" /><Variable x:TypeArguments="x:String" Name="copy" /><Variable x:TypeArguments="x:Boolean" Name="valid" />
          <Variable x:TypeArguments="x:Int32" Name="number" />
        </Sequence.Variables>{activities}</Sequence>
        """), parameters);

    private static string Set(string target, string value, string type = "x:String") => $"""
        <Assign DisplayName="Set"><Assign.To><OutArgument x:TypeArguments="{type}">[{target}]</OutArgument></Assign.To>
          <Assign.Value><InArgument x:TypeArguments="{type}">[{System.Security.SecurityElement.Escape(value)}]</InArgument></Assign.Value></Assign>
        """;

    private static string If(string condition, string then, string otherwise = "") => $"""
        <If DisplayName="If" xmlns:s="clr-namespace:System"><If.Condition><InArgument x:TypeArguments="x:Boolean">[{System.Security.SecurityElement.Escape(condition)}]</InArgument></If.Condition>
          <If.Then><Sequence DisplayName="Then">{then}</Sequence></If.Then><If.Else><Sequence DisplayName="Else">{otherwise}</Sequence></If.Else></If>
        """;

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
    [InlineData("If(answer.StartsWith(\"y\"), answer, \"/b\")", 1)]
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
    public void CodeCountsOnlyWhereItPassesTheAnswerOn(string code, int count) => Assert.Equal(count, Find("SUPER-AI-003", Ask + $"""
        <ui:InvokeCode DisplayName="Code" Language="VBNet" Code="{System.Security.SecurityElement.Escape(code).Replace("\n", "&#xA;")}"><ui:InvokeCode.Arguments>
          <InArgument x:TypeArguments="x:String" x:Key="command">[answer]</InArgument><InArgument x:TypeArguments="x:String" x:Key="folder">[copy]</InArgument>
        </ui:InvokeCode.Arguments></ui:InvokeCode>
        """).Length);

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
    public void ARequestIsAnAiStepIfItsHostIsListed(string address, bool found) => Assert.Equal(found ? 1 : 0, Find("SUPER-AI-003", $"""
        <ui:HttpClient DisplayName="Call" EndPoint="{address}"><ui:HttpClient.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ui:HttpClient.Result></ui:HttpClient>
        """ + Run).Length);

    [Fact]
    public void AnAddressInAVariableIsRead() => Assert.Single(Find("SUPER-AI-003", Set("copy", "\"https://api.openai.com/v1/responses\"") + """
        <ui:HttpClient DisplayName="Call" EndPoint="[copy]"><ui:HttpClient.Result><OutArgument x:TypeArguments="x:String">[answer]</OutArgument></ui:HttpClient.Result></ui:HttpClient>
        """ + Run));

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

    [Theory]
    [InlineData("valid", 1)]
    [InlineData("True", 1)]
    [InlineData("answer <> \"done\"", 1)]
    [InlineData("answer <> \"done\" AndAlso number > 0", 0)]
    [InlineData("rows.Count > 0", 0)]
    [InlineData("Now < in_Deadline", 0)]
    public void ALoopWithACountOrATimeInItsConditionHasALimit(string condition, int count) => Assert.Equal(count, Find("SUPER-AI-007", $"""
        <While DisplayName="Loop"><While.Condition><InArgument x:TypeArguments="x:Boolean">[{System.Security.SecurityElement.Escape(condition)}]</InArgument></While.Condition>
          <While.Body><Sequence>{Ask}</Sequence></While.Body></While>
        """).Length);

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
