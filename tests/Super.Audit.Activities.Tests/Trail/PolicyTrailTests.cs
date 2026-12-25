using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;
using UiPath.Core.Activities;
using Xunit;

namespace Super.Audit.Activities.Tests;

/// <summary>The operator's signed policy in the audit trail.</summary>
public sealed class PolicyTrailTests : IDisposable
{
    private const string Enabled = "Super.Audit.Trail.Enabled";
    private readonly PolicyFixture _fixture = new();
    private readonly TrailJob _job = new();

    public PolicyTrailTests() => _fixture.UseMachine();

    public void Dispose()
    {
        _job.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void EveryRecordNamesThePolicyAndTheChainIsValid()
    {
        _fixture.Publish(new Dictionary<string, object> { [Enabled] = true }, version: 4);
        Assert.Null(_job.Run(new StartProcess()));
        Assert.Equal([AuditChain.Started, "run.started", "process.start", "run.completed", AuditChain.Sealed], _job.Kinds);
        Assert.All(_job.Records.Where(record => record.Kind() is "run.started" or "process.start" or "run.completed"), record =>
            Assert.Equal(("central", 4), (record.Text(TelemetryConventions.PolicyId), record.GetProperty(TelemetryConventions.PolicyVersion).GetInt64())));
        Assert.Empty(_job.Verify().Findings);
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Closed")]
    public void ARejectedPolicyIsInTheChainAlsoIfItEndsTheJob(string mode)
    {
        _fixture.Machine["Super.Policy.FailMode"] = mode;
        _fixture.UseMachine();
        _fixture.Write("replaced");
        var failure = _job.Run(new StartProcess());
        Assert.Equal(mode == "Closed", failure is SuperAttachException);
        Assert.Single(_job.Kinds, "policy.rejected");
        Assert.Equal(mode == "Open", _job.Kinds.Contains("run.started"));
        // Super never attached to a blocked run, so it cannot see its end.
        Assert.Equal(mode == "Open" ? [] : ["open"], _job.Verify().Findings.Select(finding => finding.Kind));
    }

    [Fact]
    public void ARequiredTrailThatIsOffIsAGap()
    {
        _fixture.Publish(new Dictionary<string, object> { [Enabled] = true });
        Assert.Null(_job.Run(new StartProcess(), AuditTrailSettings.Off));
        Assert.Contains("AuditTrailExtension (extension_inactive)", Assert.Single(_job.Messages, line => line.Contains("SUPER-D037")));
    }
}
