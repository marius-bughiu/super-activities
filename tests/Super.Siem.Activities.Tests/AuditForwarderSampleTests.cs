using System.Activities;
using System.Activities.XamlIntegration;
using Super.Extensions;
using Xunit;

namespace Super.Siem.Activities.Tests;

/// <summary>Runs samples/super-audit-forwarder as a job.</summary>
public sealed class AuditForwarderSampleTests : IAsyncLifetime
{
    private static readonly string[] Checkpoints = ["SuperTenantAuditCheckpoint", "SuperJobCheckpoint", "SuperOrganizationAuditCheckpoint"];
    private static Activity? _sample;
    private readonly OrchestratorServer _server = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _server.DisposeAsync();

    public AuditForwarderSampleTests()
    {
        foreach (var name in Checkpoints) _server.Model.AddAsset(name, "{}");
        var time = _server.Model.Now.AddMinutes(-10);
        _server.Model.AddAudit(time);
        _server.Model.AddJob(time, time.AddSeconds(5), time.AddSeconds(9), "Faulted");
        _server.Model.AddOrganizationAudit(time, "Ada signed in");
    }

    // Compile the expressions only once, as in SampleProcessTests.
    private static Activity Sample() => _sample ??= ActivityXamlServices.Load(Path.Combine(SecurityTestData.Root, "super-audit-forwarder", "Main.xaml"),
        new ActivityXamlServicesSettings { CompileExpressions = true });

    private Exception? Run(bool everything, string deployment = "cloud") => _server.Job.Invoke(Sample(), new()
    {
        ["in_CheckpointFolder"] = "Super Audit Forwarder", ["in_RobotScope"] = "OR.Audit.Read OR.Jobs.Read OR.Assets",
        ["in_JobFolder"] = everything ? "Finance" : "", ["in_OrganizationUrl"] = everything ? _server.Address(deployment) : "",
        ["in_Organization"] = deployment == "standalone" ? "default" : ""
    });

    private string[] Kinds => [.. _server.Job.Records.Select(record => record.Kind()).Where(kind => !kind.StartsWith("run."))];

    [Theory]
    [InlineData("cloud", "/acme/audit_/")]
    [InlineData("standalone", "/default/audit_/")]
    public void ARunForwardsEverySourceAndTheNextOneSendsNothingNew(string deployment, string audit)
    {
        _server.Robot.Provider.Resource = () => Task.FromResult(_server.Address(deployment));
        Assert.Null(Run(everything: true, deployment));
        Assert.Contains(_server.Model.Requests, request => request.Url.StartsWith(audit));
        string[] expected = ["orchestrator.audit", "job.created", "job.started", "job.faulted", "orchestrator.organization_audit"];
        Assert.Equal(expected, Kinds);
        Assert.All(_server.Model.Assets, asset => Assert.StartsWith("{\"Version\":1,", (string)asset["StringValue"]!));
        _server.Model.Now = _server.Model.Now.AddMinutes(5);
        Assert.Null(Run(everything: true, deployment));
        Assert.Equal(expected, Kinds);
        Assert.Contains(_server.Headers, header => header.EndsWith(" Super Audit Forwarder"));
    }

    [Fact]
    public void OnlyTheTenantAuditIsNecessary()
    {
        Assert.Null(Run(everything: false));
        Assert.Equal(["orchestrator.audit"], Kinds);
    }

    [Fact]
    public void TheJobFailsWhenADestinationRefusesTheEvents()
    {
        using var splunk = new HecServer { TokenDisabled = true };
        RobotJob.Set("SPLUNK_URL", splunk.Address);
        RobotJob.Set("SPLUNK_TOKEN", HecServer.Token);
        Assert.Contains("SUPER-D040", Assert.IsType<InvalidOperationException>(Run(everything: false)).Message);
        Assert.Contains(_server.Job.Messages, message => message.Contains("SUPER-D040"));
        Assert.Equal("{}", _server.Model.Assets[0]["StringValue"]!.GetValue<string>());
    }
}
