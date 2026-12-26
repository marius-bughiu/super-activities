using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Security;
using Super.Extensions;
using Super.Governance.Activities;
using Xunit;
using static Super.CodingAgents.Activities.Tests.Make;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>What stops a run before the agent starts.</summary>
public sealed class SettingTests
{
    [Theory]
    [InlineData(null, CodingAgentAccess.EditFiles)]
    [InlineData("ReadOnly", CodingAgentAccess.EditFiles)]
    [InlineData("off", CodingAgentAccess.ReadOnly)]
    public async Task MoreAccessThanTheProjectPermitsStartsNothing(string? setting, CodingAgentAccess access)
    {
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) });
        scope.Access = access;
        var error = await new Job(scope, setting).Fails<CodingAgentNotAllowedException>();
        Assert.Contains(CodingAgentSettingKeys.MaxAccess, error.Message);
        Assert.False(agent.Started);
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("EditFiles")]
    public async Task AnUnknownAccessStartsNothing(string setting)
    {
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.Codex, new RunCodingAgent { Prompt = agent.Script(Agent.Codex("Done")) });
        scope.Access = (CodingAgentAccess)(-1);
        Assert.Contains("Read only or Edit files", (await new Job(scope, setting).Fails<CodingAgentException>()).Message);
        Assert.False(agent.Started);
    }

    [Theory]
    [InlineData(32_000, 0, true)]
    [InlineData(33_000, 0, false)]
    [InlineData(20_000, 14_000, false)]
    public void ACommandLineThatWindowsCannotStartNamesTheSchema(int length, int quotes, bool valid)
    {
        string[] arguments = ["-p", "--json-schema", new string('"', quotes) + new string('x', length - quotes)];
        var error = Record.Exception(() => AgentCli.CheckLength("C:\\claude.exe", arguments));
        if (valid) Assert.Null(error);
        else Assert.Contains("schema is too long", Assert.IsType<CodingAgentException>(error).Message);
    }

    [Fact]
    public async Task AnUnknownLimitPermitsNothing()
    {
        using var agent = new Agent();
        await new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) }), "Everything").Fails<CodingAgentException>();
        Assert.False(agent.Started);
    }

    [Fact]
    public async Task WithoutSettingsNoAgentStarts()
    {
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        try
        {
            using var agent = new Agent();
            var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) }), "EditFiles");
            Assert.Contains("SUPER_DISABLED", (await job.Fails<CodingAgentException>()).Message);
            Assert.False(agent.Started);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_DISABLED", null); }
    }

    [Fact]
    public async Task TheOperatorCanTurnAgentsOff()
    {
        Environment.SetEnvironmentVariable("SUPER_CODING_AGENTS_MAX_ACCESS", "Off");
        try
        {
            using var agent = new Agent();
            await new Job(agent.Scope(CodingAgent.Codex, new RunCodingAgent { Prompt = agent.Script([]) }), "EditFiles").Fails<CodingAgentNotAllowedException>();
            Assert.False(agent.Started);
        }
        finally { Environment.SetEnvironmentVariable("SUPER_CODING_AGENTS_MAX_ACCESS", null); }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("EditFiles", true)]
    [InlineData("asset:Agents", true)]
    [InlineData("Everything", false)]
    public void StudioChecksTheLimit(string text, bool valid) => Assert.Equal(valid, AccessPolicy.Validate(text).Length == 0);

    public static TheoryData<string, Action<CodingAgentScope>> Mistakes => new()
    {
        { "full path", scope => scope.WorkingFolder = "work" },
        { "does not exist", scope => scope.WorkingFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()) },
        { "whole drive", scope => scope.WorkingFolder = Path.GetPathRoot(Path.GetTempPath())! },
        { "home folder", scope => scope.WorkingFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar },
        { "folder above it", scope => scope.WorkingFolder = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))! },
        { "Timeout", scope => scope.Timeout = TimeSpan.Zero },
        { "Max turns", scope => scope.MaxTurns = 0 },
        { "Max cost", scope => scope.MaxCostUsd = 0m },
        { "Cannot find", scope => scope.Program = "no-such-agent-4711" },
        { "Cannot find", scope => scope.Program = "./claude" },
        { "UIPATH_", scope => scope.EnvironmentVariables = In(new Dictionary<string, string> { ["UiPath_Access_Token"] = "x" }) },
        { "TRACEPARENT", scope => scope.EnvironmentVariables = In(new Dictionary<string, string> { ["TRACEPARENT"] = "x" }) },
        { "API key input", scope => scope.EnvironmentVariables = In(new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "x" }) },
        { "without '='", scope => scope.EnvironmentVariables = In(new Dictionary<string, string> { ["A=B"] = "x" }) },
        { "twice", scope => scope.SecretVariables = In(new Dictionary<string, SecureString> { ["DOTNET_ROOT"] = Job.Secret("x") }) },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public async Task AMistakeInTheScopeStartsNothing(string message, Action<CodingAgentScope> change)
    {
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) });
        change(scope);
        Assert.Contains(message, (await new Job(scope).Fails<CodingAgentException>()).Message);
        Assert.False(agent.Started);
    }

    [Fact]
    public async Task ALinkToTheHomeFolderStartsNothing()
    {
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) });
        var link = Agent.Link(agent.File("link"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        try
        {
            scope.WorkingFolder = link;
            Assert.Contains("home folder", (await new Job(scope).Fails<CodingAgentException>()).Message);
            Assert.False(agent.Started);
        }
        // Before the folder around it, so that nothing behind it can be deleted.
        finally { Agent.Unlink(link); }
    }

    public static TheoryData<string, Action<RunCodingAgent>> Inputs => new()
    {
        { "prompt", run => run.Prompt = " " },
        { "prompt", run => run.Prompt = In(new string('x', RunCodingAgent.PromptLimit + 1)) },
        { "model", run => run.Model = "--dangerously-skip-permissions" },
        { "session ID", run => run.ContinueSession = "--last" },
        { "session ID", run => run.ContinueSession = "/tmp/other.jsonl" },
        { "Keep sessions", run => run.ContinueSession = Agent.Session },
        { "schema", run => run.OutputSchema = "[]" },
        { "schema", run => run.OutputSchema = "{" },
        { "schema", run => run.OutputSchema = In("{\"title\":\"" + new string('x', RunCodingAgent.SchemaLimit) + "\"}") },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public async Task AMistakeInTheStepStartsNothing(string message, Action<RunCodingAgent> change)
    {
        using var agent = new Agent();
        var step = new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) };
        change(step);
        Assert.Contains(message, (await new Job(agent.Scope(CodingAgent.ClaudeCode, step)).Fails<CodingAgentException>()).Message);
        Assert.False(agent.Started);
    }

    [Fact]
    public async Task AStepNeedsAScope() =>
        Assert.Contains("Coding Agent Scope", (await new Job(new RunCodingAgent { Prompt = "x" }).Fails<CodingAgentException>()).Message);

    [Fact]
    public void AScopeNeedsABodyAndLimitsThatItsAgentHas()
    {
        var errors = ActivityValidationServices.Validate(new CodingAgentScope { Agent = CodingAgent.Codex, WorkingFolder = "/x", MaxTurns = 3 }).Errors;
        Assert.Contains(errors, error => error.Message.Contains("requires a Body"));
        Assert.Contains(errors, error => error.Message.Contains("Codex has no such option"));
    }

    [Fact]
    public void AScopeCannotSuspendTheJob()
    {
        var scope = new CodingAgentScope { WorkingFolder = "/x", Body = new() { Handler = new Persist() } };
        Assert.Contains(ActivityValidationServices.Validate(scope).Errors, error => error.Message.Contains("cannot be suspended"));
    }

    [Fact]
    public async Task ABudgetCountsTheNewCostsOfAContinuedSession()
    {
        using var agent = new Agent();
        var session = Guid.NewGuid().ToString();
        AiUsageExtension counter;
        using (new RuntimeScope(null, new RunConfiguration(new Job.Settings(new() { [GovernanceSettingKeys.AiBudget] = """{"job":{"cost":{"USD":1}}}""" })))) counter = new();
        RunCodingAgent Run(decimal total, bool first = false) => new()
        {
            Prompt = agent.Script([Agent.Result(cost: total, session: session)]), ContinueSession = first ? null : session
        };
        var scope = agent.Scope(CodingAgent.ClaudeCode, Run(0.5m, first: true), Run(0.75m), Run(1m), Run(1.25m));
        scope.KeepSessions = true;
        var job = new Job(scope, observer: counter);
        await job.Fails<AiBudgetExceededException>();
        Assert.Equal(["completed", "completed", "completed", "blocked"], job.Records.Where(record => Job.Field(record, SecurityRecord.Name) == "ai.call")
            .Select(record => Job.Field(record, TelemetrySchema.Prefix + "ai.outcome")));
    }

    [Fact]
    public async Task AUsedUpBudgetStopsTheNextRun()
    {
        using var agent = new Agent();
        AiUsageExtension counter;
        using (new RuntimeScope(null, new RunConfiguration(new Job.Settings(new() { [GovernanceSettingKeys.AiBudget] = """{"job":{"calls":1}}""" })))) counter = new();
        var run = () => new RunCodingAgent { Prompt = agent.Script([Agent.Result()]) };
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, run(), run()), observer: counter);
        await job.Fails<AiBudgetExceededException>();
        Assert.Equal(["completed", "blocked"], job.Records.Where(record => Job.Field(record, SecurityRecord.Name) == "ai.call")
            .Select(record => Job.Field(record, TelemetrySchema.Prefix + "ai.outcome")));
    }
}
