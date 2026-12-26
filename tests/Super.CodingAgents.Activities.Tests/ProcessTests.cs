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
