using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Super.Cli.Guard;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Guard;

// The payloads and answers follow the documentation that docs/agent-guard.md lists. No agent runs here.
public sealed class GuardHookTests : IDisposable
{
    private readonly GuardFolder _guard = new();
    public void Dispose() => _guard.Dispose();

    [Fact]
    public void EachAgentGetsItsDocumentedAnswer()
    {
        JsonNode Answer(string agent, string command) => JsonNode.Parse(_guard.Send(GuardFolder.Payload(agent, command), agent))!;
        foreach (string agent in new[] { "claude-code", "codex" })
        {
            var output = Answer(agent, "uip rpa publish")["hookSpecificOutput"]!.AsObject();
            Assert.Equal("PreToolUse", output["hookEventName"]!.GetValue<string>());
            Assert.Equal(agent == "codex" ? "deny" : "ask", output["permissionDecision"]!.GetValue<string>());
            Assert.Contains("uip rpa publish", output["permissionDecisionReason"]!.GetValue<string>());
        }
        Assert.Equal(["permissionDecision", "permissionDecisionReason"], Answer("copilot-cli", "uip rpa publish").AsObject().Select(item => item.Key));
        foreach (string agent in new[] { "gemini-cli", "antigravity" })
            Assert.Equal(["decision", "reason"], Answer(agent, "uip rpa publish").AsObject().Select(item => item.Key));
        // Its "ask" does not ask again after "Always Allow".
        Assert.Equal("force_ask", Answer("antigravity", "uip rpa publish")["decision"]!.GetValue<string>());
    }

    [Fact]
    public void CopilotSendsItsArgumentsInThreeForms()
    {
        string Decide(string payload) => GuardFolder.Decision(_guard.Send(payload, "copilot-cli"));
        Assert.Equal("ask", Decide("""{"sessionId":"s","timestamp":1,"cwd":"/","toolName":"bash","toolArgs":"{\"command\":\"uip rpa publish\"}"}"""));
        Assert.Equal("ask", Decide("""{"sessionId":"s","timestamp":1,"cwd":"/","toolName":"powershell","toolArgs":{"command":"& uip rpa publish"}}"""));
        Assert.Equal("ask", Decide("""{"session_id":"s","hook_event_name":"PreToolUse","cwd":"/","tool_name":"Bash","tool_input":{"command":"uip rpa publish"}}"""));
        Assert.Equal("none", Decide("""{"sessionId":"s","timestamp":1,"cwd":"/","toolName":"view","toolArgs":"{\"path\":\"uip\"}"}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("uip rpa analyze")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tool_name":"Bash"}""")]
    [InlineData("""{"tool_name":"Bash","tool_input":{}}""")]
    [InlineData("""{"tool_name":"Bash","tool_input":{"command":["uip"]}}""")]
    [InlineData("""{"tool_name":"Bash","tool_input":{"command":"ls","command":"uip rpa publish"}}""")]
    [InlineData("""{"hook_event_name":"PostToolUse","tool_name":"Bash","tool_input":{"command":"uip rpa analyze"}}""")]
    public void AnInputInAnotherFormatIsDenied(string payload)
    {
        foreach (var hook in AgentHook.All.Where(hook => !payload.Contains("Bash") || hook.Bash.Concat(hook.EitherShell).Contains("Bash")))
            Assert.Equal("deny", GuardFolder.Decision(_guard.Send(payload, hook.Name)));
        Assert.All(_guard.Records(), record => Assert.Equal("input", record["agent.rule"]));
    }

    [Fact]
    public void AByteOrderMarkAndOtherToolsPass()
    {
        Assert.Equal("allow", GuardFolder.Decision(_guard.Send("\ufeff" + GuardFolder.Payload("claude-code", "uip rpa analyze"))));
        Assert.Equal("none", _guard.Decide("uip rpa publish", tool: "Read"));
    }

    // Its shell tools are not the only way to run a command.
    [Fact]
    public void ClaudeCodeAlsoRunsCommandsInMonitorAndInSkills()
    {
        string Monitor(string input) => GuardFolder.Decision(_guard.Send($$$"""{"session_id":"s","hook_event_name":"PreToolUse","cwd":"/","tool_name":"Monitor","tool_input":{{{input}}}}"""));
        Assert.Equal("ask", Monitor("""{"command":"uip rpa publish","description":"d","timeout_ms":1000}"""));
        Assert.Equal("allow", Monitor("""{"command":"uip rpa analyze"}"""));
        // It can watch a WebSocket instead of a command.
        Assert.Equal("none", Monitor("""{"ws":{"url":"wss://example.com/uip"},"description":"uip"}"""));
        Assert.Equal("ask", Monitor("""{"ws":{"url":"wss://example.com"},"command":"uip rpa publish"}"""));
        foreach (string unknown in new[] { """{"ws":{"url":"wss://example.com"},"command":["uip"]}""", """{"description":"d"}""" }) Assert.Equal("deny", Monitor(unknown));

        string Skill(string command, string tool = "Bash") => new JsonObject
        {
            ["session_id"] = "s", ["cwd"] = "/", ["hook_event_name"] = "PreSkillShellCommand", ["tool_name"] = tool, ["tool_input"] = new JsonObject { ["command"] = command },
            ["tool_use_id"] = "call-1", ["command_name"] = "release", ["command_source"] = "projectSettings", ["invoked_by"] = "claude"
        }.ToJsonString();
        // This hook cannot ask, and it takes the answer of the other event.
        var answer = JsonNode.Parse(_guard.Send(Skill("uip rpa publish")))!["hookSpecificOutput"]!;
        Assert.Equal(("PreToolUse", "deny"), (answer["hookEventName"]!.GetValue<string>(), answer["permissionDecision"]!.GetValue<string>()));
        Assert.Contains("this hook cannot ask", answer["permissionDecisionReason"]!.GetValue<string>());
        Assert.Equal(("deny", "class: publish"), (_guard.Records()[^1]["agent.decision"], _guard.Records()[^1]["agent.rule"]));
        Assert.Equal("deny", GuardFolder.Decision(_guard.Send(Skill("& uip rpa publish", "PowerShell"))));
        Assert.Equal("allow", GuardFolder.Decision(_guard.Send(Skill("uip rpa analyze"))));
        Assert.Equal("none", GuardFolder.Decision(_guard.Send(Skill("git status"))));
        // No other agent has this event.
        Assert.Equal("deny", GuardFolder.Decision(_guard.Send(Skill("uip rpa analyze"), "codex")));
    }


    [Fact]
    public void AnInputWithoutEndIsDenied()
    {
        string payload = GuardFolder.Payload("claude-code", new string('a', 9 * 1024 * 1024));
        Assert.Equal("deny", GuardFolder.Decision(_guard.Send(payload)));
    }

    [Fact]
    public void WrongOptionsDenyInTheFormatOfAKnownAgent()
    {
        (int, string, string) Run(params string[] args)
        {
            var (output, error) = (new StringWriter(), new StringWriter());
            return (GuardCommand.Run(["guard", .. args], Stream.Null, output, error), output.ToString(), error.ToString());
        }
        foreach (string[] extra in new string[][] { ["--polcy", "x"], ["--policy"], ["--audit", "relative"], ["--agent", "codex"] })
        {
            var (exit, output, error) = Run(["--agent", "antigravity", .. extra]);
            Assert.Equal((0, "deny"), (exit, GuardFolder.Decision(output)));
            Assert.Contains("super guard --agent", error);
        }
        foreach (string[] args in new string[][] { [], ["--agent"], ["--agent", "other"], ["--policy", "x"] })
        {
            var (exit, output, error) = Run(args);
            Assert.Equal((2, ""), (exit, output));
            Assert.Contains("super guard --agent", error);
        }
        Assert.Equal(0, Run("--help").Item1);
    }

    [Theory]
    [InlineData("claude-code.settings.json", "claude-code", "PreToolUse")]
    [InlineData("claude-code.settings.json", "claude-code", "PreSkillShellCommand")]
    [InlineData("codex.hooks.json", "codex", "PreToolUse")]
    [InlineData("copilot-cli.hooks.json", "copilot-cli", "preToolUse")]
    [InlineData("gemini-cli.settings.json", "gemini-cli", "BeforeTool")]
    [InlineData("antigravity.hooks.json", "antigravity", "PreToolUse")]
    public async Task TheTemplatesStartTheGuardAndBlockWithoutIt(string file, string agent, string eventName)
    {
        var root = JsonNode.Parse(File.ReadAllText(GuardFolder.File(file)))!;
        var entry = (root["hooks"] ?? root["super-guard"])![eventName]!.AsArray().Single()!;
        var hook = entry["hooks"]?.AsArray().Single() ?? entry;
        var known = AgentHook.All.Single(item => item.Name == agent);
        // Copilot, Codex and Claude Code match the whole name of the tool.
        string[] tools = entry["matcher"]!.GetValue<string>().Trim('^', '$').Split('|');
        string[] shells = [.. known.Bash, .. known.PowerShell, .. known.EitherShell];
        Assert.All(tools, tool => Assert.Contains(tool, shells));
        // A shell tool that the template leaves out runs without the guard. Copilot has a second name for its tool in another format,
        // and a skill can only use the two shells.
        if (eventName == "PreSkillShellCommand") Assert.Equal(["Bash", "PowerShell"], tools);
        else if (agent != "copilot-cli") Assert.Equal(shells.Order(), tools.Order());

        string program = (hook["exec"] ?? hook["command"])!.GetValue<string>();
        if (hook["args"] is JsonArray args)
        {
            // Claude Code starts the program directly and blocks when that fails. The cloud agent of Copilot ignores exec.
            Assert.Equal(("claude-code", "super", $"guard --agent {agent}"), (agent, program, string.Join(' ', args.Select(arg => arg!.GetValue<string>()))));
            Assert.Equal("block", hook["onFailure"]!.GetValue<string>());
            return;
        }
        if (agent == "copilot-cli") Assert.Equal($"super guard --agent {agent}", program);
        else Assert.StartsWith($"super guard --agent {agent} || ", program);
        if (OperatingSystem.IsWindows()) return;
        var start = new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", program }, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PATH"] = _guard.Root;
        using var process = Process.Start(start)!;
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (agent == "antigravity") Assert.Equal((0, "deny"), (process.ExitCode, GuardFolder.Decision(output)));
        // Copilot denies after every error code.
        else if (agent == "copilot-cli") Assert.NotEqual(0, process.ExitCode);
        else Assert.Equal(2, process.ExitCode);
    }

    [Fact]
    public void ThePermissionTemplateIsAtLeastAsStrictAsTheDefaultPolicy()
    {
        var rules = JsonNode.Parse(File.ReadAllText(GuardFolder.File("claude-code.permissions.json")))!["permissions"]!;
        string[] Rules(string kind) => rules[kind]!.AsArray().Select(rule => rule!.GetValue<string>()["Bash(uip ".Length..^1]).ToArray();
        var table = UipCommands.Load().All;
        IEnumerable<CommandClass> Classes(string rule) => rule.TrimEnd('*', ' ') is var name
            ? table.Where(item => item.Key == name || item.Key.StartsWith(name + " ", StringComparison.Ordinal)).Select(item => item.Value) : [];

        Assert.All(Rules("allow").Where(rule => !rule.StartsWith('-')), rule =>
        {
            Assert.NotEmpty(Classes(rule));
            Assert.All(Classes(rule), kind => Assert.True(kind is CommandClass.Local or CommandClass.Read, rule));
        });
        Assert.All(Rules("ask").Where(rule => !rule.Contains("--")), rule => Assert.NotEmpty(Classes(rule)));
        Assert.All(Rules("deny"), rule => Assert.Contains(Classes(rule), kind => kind is CommandClass.CredentialRead or CommandClass.Destructive));
        Assert.Contains("rpa publish *", Rules("ask"));
        Assert.Contains("rpa remote *", Rules("ask"));
    }

    [Fact]
    public void ThePolicySampleIsValid()
    {
        string policy = GuardFolder.File("policy.json");
        Assert.Empty(JsonSchemaValidator.Validate(File.ReadAllText(policy), File.ReadAllText(GuardFolder.File("policy.schema.json"))));
        Assert.Equal("allow", _guard.Decide("uip rpa analyze", policy: policy));
        Assert.Equal("ask", _guard.Decide("uip or jobs start Key --tenant Development --folder-path Shared/Agents", policy: policy));
        Assert.Equal("deny", _guard.Decide("uip or jobs start Key", policy: policy));
    }
}
