using System.Diagnostics;
using Super.Extensions;
using Xunit;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>An agent and what it starts never outlive the step.</summary>
public sealed class ProcessTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATimeoutEndsTheAgentAndItsChild(bool ownSession)
    {
        using var agent = new Agent();
        var scope = agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script(child: "ids", session: ownSession, wait: true) });
        scope.Timeout = TimeSpan.FromSeconds(8);
        var job = new Job(scope);
        Assert.Contains("did not finish", (await job.Fails<CodingAgentTimeoutException>()).Message);
        var ids = await agent.Processes("ids");
        await Agent.Until(() => !ids.Any(Agent.Runs));
        Assert.Equal("canceled", Job.Field(Assert.Single(job.Records), Ai + "outcome"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheEndOfTheJobEndsTheAgentAndItsChild(bool abort)
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.Codex, new RunCodingAgent { Prompt = agent.Script(child: "ids", wait: true) }));
        job.App.Run();
        var ids = await agent.Processes("ids");
        Assert.All(ids, id => Assert.True(Agent.Runs(id)));
        if (abort) job.App.Abort("Stop");
        else job.App.Cancel(TimeSpan.FromSeconds(30));
        await job.End();
        await Agent.Until(() => !ids.Any(Agent.Runs));
        await Agent.Until(() => job.Records.Length == 1);
        Assert.Equal("canceled", Job.Field(job.Records[0], Ai + "outcome"));
    }

    [Fact]
    public async Task AnAbortRecordsWhatTheAgentHasReported()
    {
        using var agent = new Agent();
        // An agent that has an answer but does not end.
        var prompt = agent.Script([Agent.Init, Agent.Result(cost: 0.5m)], child: "ids", wait: true);
        var variables = new Dictionary<string, string> { ["DOTNET_ROOT"] = Agent.Runtime };
        var session = new CodingAgentSession(new ClaudeCodeCli(), Agent.Program, agent.Work, variables, [], CodingAgentAccess.ReadOnly,
            TimeSpan.FromMinutes(5), null, null, KeepSessions: false);
        var run = new AgentRun(session, new(prompt, agent.Work, CodingAgentAccess.ReadOnly), null, null);
        var work = Task.Run(() => run.RunAsync(CancellationToken.None));
        await Agent.Until(() => run.Answer.Finished);
        run.Abort();
        Check();
        await work.WaitAsync(TimeSpan.FromSeconds(60));
        Check();
        var ids = await agent.Processes("ids");
        await Agent.Until(() => !ids.Any(Agent.Runs));

        void Check()
        {
            var record = run.Record;
            Assert.Equal((AiCallOutcome.Canceled, 3210, 40, 0.5m), (record.Outcome, record.InputTokens, record.OutputTokens, record.Cost));
            Assert.Equal((Agent.Session, "claude-example-1", "Done"), (record.ConversationId, record.ResponseModel, record.Output));
            Assert.True(record.Duration > TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task AForgottenChildEndsWithTheAgent()
    {
        using var agent = new Agent();
        var job = new Job(agent.Scope(CodingAgent.ClaudeCode, new RunCodingAgent { Prompt = agent.Script([Agent.Result()], child: "ids") }));
        await job.Succeeds();
        var ids = await agent.Processes("ids");
        // .NET follows the parent of each process on macOS and misses a child whose parent ended first.
        if (OperatingSystem.IsMacOS())
        {
            using var left = Process.GetProcessById(ids[1]);
            left.Kill();
        }
        await Agent.Until(() => !ids.Any(Agent.Runs));
    }
}
