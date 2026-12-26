using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using System.Security;
using System.Text.Json;
using Super.Extensions;
using Xunit;
using static Super.CodingAgents.Activities.Tests.Make;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>Whole workflows with a program that stands in for the agent.</summary>
public sealed class RunTests
{
    private const string Schema = """{ "type": "object", "properties": { "count": { "type": "integer" } } }""";
    private const string Ai = TelemetrySchema.Prefix + "ai.";

    [Fact]
    public async Task ClaudeCodeReturnsItsAnswer()
    {
        using var agent = new Agent();
        Slot<string> text = new(), structured = new(), session = new();
        Slot<long> input = new(), output = new();
        Slot<decimal> cost = new();
        Slot<string[]> denied = new();
        var prompt = agent.Script([Agent.Init, "a note of a launcher", "{\"type\":\"new\"}", "[]", Agent.Result("Grüße", """{"count":2}""", denied: "Edit")], note: "Prüfe\n/clear \"x\"");
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent
        {
            Prompt = prompt, OutputSchema = Schema, Model = "sonnet", Text = text.Out, StructuredOutput = structured.Out, SessionId = session.Out,
            InputTokens = input.Out, OutputTokens = output.Out, CostUsd = cost.Out, DeniedTools = denied.Out
        }));
        await job.Succeeds();

        Assert.Equal(("Grüße", """{"count":2}""", Agent.Session), (text.Value, structured.Value, session.Value));
        Assert.Equal((3210, 40, 0.0125m), (input.Value, output.Value, cost.Value));
        Assert.Equal(["Edit"], denied.Value);
        Assert.Equal(prompt, agent.Received.GetProperty("prompt").GetString());
        Assert.EndsWith("work", agent.Received.GetProperty("folder").GetString());
        Assert.Equal(["--bare", "-p", "--output-format", "stream-json", "--verbose", "--setting-sources", "user", "--strict-mcp-config",
            "--disable-slash-commands", "--tools", "Read,Glob,Grep", "--permission-mode", "dontAsk", "--model", "sonnet",
            "--json-schema", """{"type":"object","properties":{"count":{"type":"integer"}}}""", "--no-session-persistence"], agent.Arguments);

        var record = Assert.Single(job.Records);
        Assert.Equal("completed", Job.Field(record, Ai + "outcome"));
        Assert.Equal("invoke_agent", Job.Field(record, "gen_ai.operation.name"));
        Assert.Equal("Claude Code", Job.Field(record, "gen_ai.agent.name"));
        Assert.Equal("anthropic", Job.Field(record, "gen_ai.provider.name"));
        Assert.Equal("3210", Job.Field(record, "gen_ai.usage.input_tokens"));
        Assert.Contains(Job.Hash(prompt), record.ToString());
        Assert.DoesNotContain("Grüße", JsonSerializer.Serialize(record));
        Assert.Contains("0.0125", record.ToString());
    }

    [Fact]
    public async Task CodexReturnsItsAnswer()
    {
        using var agent = new Agent();
        Slot<string> text = new(), structured = new(), session = new();
        Slot<long> input = new();
        Slot<decimal> cost = new();
        Slot<string[]> denied = new();
        var job = new Job(agent.Scope(CodingAgent.Codex, new RunCodingAgent
        {
            Prompt = agent.Script(Agent.Codex("""{"count":2}""")), OutputSchema = Schema, Text = text.Out, StructuredOutput = structured.Out,
            SessionId = session.Out, InputTokens = input.Out, CostUsd = cost.Out, DeniedTools = denied.Out
        }));
        await job.Succeeds();

        Assert.Equal(("""{"count":2}""", """{"count":2}""", Agent.Session), (text.Value, structured.Value, session.Value));
        Assert.Equal((500, 0m), (input.Value, cost.Value));
        Assert.Equal(["command_execution"], denied.Value);
        Assert.Equal("""{"type":"object","properties":{"count":{"type":"integer"}}}""", agent.Received.GetProperty("schema").GetString());
        var arguments = agent.Arguments;
        string file = arguments[Array.IndexOf(arguments, "--output-schema") + 1];
        Assert.False(Directory.Exists(Path.GetDirectoryName(file)));
        Assert.Equal(["exec", "--json", "--color", "never", "-C", agent.Work, "--sandbox", "read-only", "--skip-git-repo-check", "--ignore-user-config", "--ignore-rules",
            "-c", "approval_policy=never", "-c", "web_search=disabled", "-c", "project_doc_max_bytes=0", "-c", "features.apps=false",
            "-c", "shell_environment_policy.inherit=core",
            "-c", "shell_environment_policy.ignore_default_excludes=false", "-c", "check_for_update_on_startup=false",
            "--output-schema", file, "--ephemeral", "-"], arguments);
        Assert.Equal("openai", Job.Field(Assert.Single(job.Records), "gen_ai.provider.name"));
        Assert.Equal(Agent.Key, agent.Variable("CODEX_API_KEY"));
    }

    [Theory]
    [InlineData(CodingAgent.ClaudeCode)]
    [InlineData(CodingAgent.Codex)]
    public async Task TheProjectCanPermitChangesAndSessions(CodingAgent kind)
    {
        using var agent = new Agent();
        var scope = agent.Scope(kind, new RunCodingAgent
        {
            Prompt = agent.Script(kind == CodingAgent.Codex ? Agent.Codex("Done") : [Agent.Result()]), ContinueSession = Agent.Session
        });
        (scope.Access, scope.KeepSessions) = (CodingAgentAccess.EditFiles, true);
        if (kind == CodingAgent.ClaudeCode) (scope.MaxTurns, scope.MaxCostUsd) = (5, 1.5m);
        var job = new Job(scope, "EditFiles");
        await job.Succeeds();
        var line = string.Join(' ', agent.Arguments);
        if (kind == CodingAgent.Codex)
        {
            // Without its own folder, a continued session works in the one of its first run.
            Assert.Contains($"-C {agent.Work} --sandbox workspace-write", line);
            Assert.EndsWith($"resume {Agent.Session} -", line);
            Assert.DoesNotContain("--ephemeral", line);
        }
        else
        {
            Assert.Contains("--tools Read,Glob,Grep,Edit,Write --permission-mode acceptEdits --max-turns 5 --max-budget-usd 1.5", line);
            Assert.EndsWith($"--resume {Agent.Session}", line);
            Assert.DoesNotContain("--no-session-persistence", line);
        }
    }

    [Fact]
    public async Task AContinuedSessionRecordsOnlyItsNewCosts()
    {
        using var agent = new Agent();
        string known = Guid.NewGuid().ToString(), free = Guid.NewGuid().ToString(), unknown = Guid.NewGuid().ToString();
        RunCodingAgent Run(string session, decimal total, bool first = false) => new()
        {
            Prompt = agent.Script([Agent.Result(cost: total, session: session)]), ContinueSession = first ? null : session.ToUpperInvariant()
        };
        // The fourth one starts again at zero, as it does after a run that did not end normally.
        var scope = agent.Scope(CodingAgent.ClaudeCode, Run(known, 0.5m, first: true), Run(known, 0.8m), Run(known, 0.8m), Run(known, 0.2m),
            Run(free, 0m, first: true), Run(free, 0.25m), Run(unknown, 3m), Run(unknown, 3.25m));
        scope.KeepSessions = true;
        var job = new Job(scope);
        await job.Succeeds();
        Assert.Equal([0.5m, 0.3m, 0m, 0.2m, 0m, 0.25m, null, 0.25m], job.Records.Select(Cost));
    }

    [Fact]
    public async Task ACrashDoesNotHideWhatTheAgentReportedBefore()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result(cost: 0.5m), Agent.Crash()], 1) }));
        var failure = await job.Fails<CodingAgentFailedException>();
        Assert.Equal(("error_during_execution", "Crash"), (failure.Code, failure.AgentMessage));
        var record = Assert.Single(job.Records);
        Assert.Equal(0.5m, Cost(record));
        Assert.Equal(("3210", "40"), (Job.Field(record, "gen_ai.usage.input_tokens"), Job.Field(record, "gen_ai.usage.output_tokens")));
    }

    [Fact]
    public async Task TheZerosOfACrashAreNoCosts()
    {
        using var agent = new Agent();
        string known = Guid.NewGuid().ToString(), unknown = Guid.NewGuid().ToString();
        RunCodingAgent Run(string session, decimal total, bool first = false) => new()
        {
            Prompt = agent.Script([Agent.Result(cost: total, session: session)]), ContinueSession = first ? null : session
        };
        Activity Crash(string session, bool first = false) => new TryCatch
        {
            Try = new RunCodingAgent { Prompt = agent.Script([Agent.Crash(session)], 1), ContinueSession = first ? null : session },
            Catches = { new Catch<CodingAgentFailedException>() }
        };
        var scope = agent.Scope(CodingAgent.ClaudeCode, Run(known, 0.5m, first: true), Crash(known), Run(known, 0.75m),
            Crash(unknown, first: true), Run(unknown, 0.75m));
        scope.KeepSessions = true;
        var job = new Job(scope);
        await job.Succeeds();
        Assert.Equal([0.5m, null, 0.25m, null, null], job.Records.Select(Cost));
        Assert.Equal(["40", null, "40", null, "40"], job.Records.Select(record => Job.Field(record, "gen_ai.usage.output_tokens")));
    }

    private static decimal? Cost(JsonElement record) =>
        Job.Field(record, Ai + "cost_amount") is { } cost ? decimal.Parse(cost, CultureInfo.InvariantCulture) : null;

    [Fact]
    public async Task ASchemaKeepsItsLengthAsAnArgument()
    {
        using var agent = new Agent();
        const string schema = """{"title":"注文 <a> & 'b' + \"c\""}""";
        await new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result(structured: "{}")]), OutputSchema = schema })).Succeeds();
        Assert.Contains(schema, agent.Arguments);
    }

    [Fact]
    public async Task TheAgentGetsNoVariablesOfTheJob()
    {
        Environment.SetEnvironmentVariable("UIPATH_ACCESS_TOKEN", "synthetic-robot-token");
        Environment.SetEnvironmentVariable("CODING_AGENT_TEST_SECRET", "synthetic-robot-token");
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) });
        scope.SecretVariables = In(new Dictionary<string, SecureString> { ["EXTRA_TOKEN"] = Job.Secret("synthetic-extra-1") });
        var job = new Job(scope);
        await job.Succeeds();
        Assert.DoesNotContain("synthetic-robot-token", agent.Received.ToString());
        Assert.DoesNotContain("UIPATH", agent.Received.GetProperty("variables").ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((Agent.Key, "synthetic-extra-1", "1"), (agent.Variable("ANTHROPIC_API_KEY"), agent.Variable("EXTRA_TOKEN"), agent.Variable("DISABLE_AUTOUPDATER")));
        Assert.All(agent.Arguments, argument => Assert.DoesNotContain(Agent.Key, argument));
        Assert.All(job.Log, line => Assert.DoesNotContain(Agent.Key, line));
        Assert.DoesNotContain(Agent.Key, Assert.Single(job.Records).ToString());
        // The trace of the job goes on in the agent.
        var parent = agent.Variable("TRACEPARENT")!;
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$", parent);
        Assert.Contains(parent.Split('-')[1], Assert.Single(job.Records).ToString());
    }

    [Fact]
    public async Task ARunWithoutSuperInitializeHasNoTrace()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) }), initialize: false);
        await job.Succeeds();
        Assert.Null(agent.Variable("TRACEPARENT"));
    }

    [Theory]
    [InlineData("error_max_turns", false, 1, "error_max_turns")]
    [InlineData("error_max_budget_usd", true, 1, "error_max_budget_usd")]
    [InlineData("success", true, 1, "api_error")]
    [InlineData("success", false, 3, "exit_code_3")]
    public async Task AFailureOfClaudeCodeHasACodeAndKeepsItsTextOutOfTheMessage(string subtype, bool error, int exit, string code)
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode,
            new RunCodingAgent { Prompt = agent.Script([Agent.Result("Secret text", subtype: subtype, error: error)], exit, error: "Secret text") }));
        var failure = await job.Fails<CodingAgentFailedException>();
        Assert.Equal(code, failure.Code);
        Assert.Equal(code == "exit_code_3" ? null : "Secret text", failure.AgentMessage);
        Assert.DoesNotContain("Secret text", failure.Message);
        Assert.All(job.Log, line => Assert.DoesNotContain("Secret text", line));
        var record = Assert.Single(job.Records);
        Assert.Equal("failed", Job.Field(record, Ai + "outcome"));
        // Tokens count although the run failed.
        Assert.Equal("40", Job.Field(record, "gen_ai.usage.output_tokens"));
    }

    [Fact]
    public async Task AFailedTurnOfCodexHasACode()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.Codex, new RunCodingAgent
        {
            Prompt = agent.Script([$$$"""{"type":"turn.failed","error":{"message":"No credits for {{{Agent.Key}}}."}}"""], 1)
        }));
        var failure = await job.Fails<CodingAgentFailedException>();
        Assert.Equal(("turn_failed", $"No credits for {ValueRedaction.RedactedValue}."), (failure.Code, failure.AgentMessage));
    }

    [Fact]
    public async Task AnAgentWithoutAResultExplainsItselfOnlyInTheException()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent
        {
            Prompt = agent.Script(exit: 2, error: new string('x', 2000) + $" unknown option for {Agent.Key} in the merger plan")
        }));
        var failure = await job.Fails<CodingAgentFailedException>();
        Assert.Equal("exit_code_2", failure.Code);
        Assert.Equal(2000, failure.AgentMessage!.Length);
        Assert.EndsWith($" unknown option for {ValueRedaction.RedactedValue} in the merger plan", failure.AgentMessage);
        // The agent can repeat a part of the prompt, which no filter knows.
        Assert.DoesNotContain("merger", failure.Message);
        Assert.All(job.Log, line => Assert.DoesNotContain("merger", line));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AShortSecretStaysOutOfTheException(bool result)
    {
        using var agent = new Agent();
        const string text = "The PIN 123 is wrong";
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent
        {
            Prompt = result ? agent.Script([Agent.Result(text, error: true)], 1) : agent.Script(exit: 1, error: text)
        });
        // The replacement for a secret has the letter of two others in it.
        scope.SecretVariables = In(new Dictionary<string, SecureString>
        {
            ["PIN"] = Job.Secret("123"), ["LETTER"] = Job.Secret("e"), ["AGAIN"] = Job.Secret("e"), ["EMPTY"] = Job.Secret("")
        });
        var failure = await new Job(scope).Fails<CodingAgentFailedException>();
        Assert.Equal("Th[redacted] PIN [redacted] is wrong", failure.AgentMessage);
    }

    [Fact]
    public async Task AnEndWithoutAResultIsAFailure()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.Codex, new RunCodingAgent { Prompt = agent.Script(Agent.Codex("Half")[..^1]) }));
        Assert.Equal("no_result", (await job.Fails<CodingAgentFailedException>()).Code);
    }

    [Theory]
    [InlineData(CodingAgent.ClaudeCode)]
    [InlineData(CodingAgent.Codex)]
    public async Task AMissingStructuredOutputIsAFailure(CodingAgent kind)
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(kind, new RunCodingAgent
        {
            Prompt = agent.Script(kind == CodingAgent.Codex ? Agent.Codex("I cannot do that") : [Agent.Result("I cannot do that")]), OutputSchema = Schema
        }));
        await job.Fails<CodingAgentOutputException>();
        Assert.Equal("failed", Job.Field(Assert.Single(job.Records), Ai + "outcome"));
    }

    [Fact]
    public async Task TooMuchOutputEndsTheAgent()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script(longLine: 20, wait: true, child: "ids") }));
        Assert.Equal("output_too_large", (await job.Fails<CodingAgentFailedException>()).Code);
        var ids = await agent.Processes("ids");
        await Agent.Until(() => !ids.Any(Agent.Runs));
    }

    [Fact]
    public async Task RunsInParallelDoNotMix()
    {
        Agent[] agents = [new(), new(), new()];
        var texts = agents.Select(_ => new Slot<string>()).ToArray();
        var work = new System.Activities.Statements.Parallel();
        for (int i = 0; i < agents.Length; i++)
            work.Branches.Add(agents[i].Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agents[i].Script([Agent.Result($"Answer {i}")]), Text = texts[i].Out }));
        var job = new Job(work);
        await job.Succeeds();
        Assert.Equal(["Answer 0", "Answer 1", "Answer 2"], texts.Select(text => text.Value));
        Assert.Equal(3, job.Records.Length);
        foreach (var agent in agents) agent.Dispose();
    }

    [Fact]
    public async Task ThePromptAndTheAnswerStayOutOfTelemetry()
    {
        using var agent = new Agent();
        var observer = new Observer();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result("synthetic-answer")], note: "synthetic-prompt") }),
            settings: new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true", [SuperExtensionsSettingKeys.AiPreviews] = "true" }, observer: observer);
        await job.Succeeds();
        Assert.Contains(nameof(RunCodingAgent), observer.Seen.Select(item => item.Type));
        Assert.All(observer.Seen, item => Assert.DoesNotContain("synthetic", item.Values));
        Assert.All(job.Log, line => Assert.DoesNotContain("synthetic", line));
        Assert.DoesNotContain("synthetic", Assert.Single(job.Records).ToString());
    }

    private sealed class Observer : IActivityExtension
    {
        internal List<(string Type, string Values)> Seen { get; } = [];
        public string Name => nameof(Observer);
        public bool CapturesArguments => true;
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);
        private void Add(ExtensionExecutionContext context) =>
            Seen.Add((context.Activity.TypeName.Split('.')[^1], string.Join("|", context.Arguments.Select(item => item.Value))));
    }
}
