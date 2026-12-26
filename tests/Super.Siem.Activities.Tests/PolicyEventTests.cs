using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Xunit;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities.Tests;

/// <summary>The operator's policy in the security events of a job that uses this package.</summary>
public sealed class PolicyEventTests : IDisposable
{
    private const string Subject = SecurityRecord.Prefix + "policy_subject", Reason = SecurityRecord.Prefix + "policy_reason";
    private readonly PolicyFixture _fixture = new();
    private readonly RobotJob _job = new();

    public PolicyEventTests() => _fixture.UseMachine();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        _job.Dispose();
        _fixture.Dispose();
    }

    private static Sequence Workflow() => new()
    {
        Activities =
        {
            new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle | WorkflowEvents.Faults },
            new WriteLine { Text = "work" },
            new SendSecurityEvent { EventName = "Approved" }
        }
    };

    private static string[] Kinds(IEnumerable<JsonElement> records) => [.. records.Select(record => record.Kind())];

    [Fact]
    public void EveryRecordOfARunNamesItsPolicy()
    {
        _fixture.Publish(new Dictionary<string, object> { ["Super.Siem.Enabled"] = true }, version: 41);
        // The project's own redaction rules cannot hide the policy.
        _job.ProjectSettings["Super.Extensions.RedactionPolicy"] = """{"allowListOnly":true}""";
        Assert.Null(_job.Run(Workflow()));
        var records = _job.Records.Select(record => SecurityTestData.Produced(record.GetRawText())).ToArray();
        Assert.Contains("run.started", Kinds(records));
        Assert.Contains("business", Kinds(records));
        Assert.All(records, record =>
        {
            Assert.Equal(("central", 41), (record.Text(PolicyId), record.GetProperty(PolicyVersion).GetInt64()));
            Assert.Equal(64, record.Text(PolicySha256)!.Length);
        });
    }

    [Fact]
    public void ThePolicyTurnsTheEventsOnAgainstTheOtherSettings()
    {
        RobotJob.Set("ENABLED", "false");
        _fixture.Publish(new Dictionary<string, object> { ["Super.Siem.Enabled"] = true });
        Assert.Null(_job.Run(Workflow()));
        Assert.Contains("run.completed", Kinds(_job.Records));
        Assert.Contains(_job.Messages, line => line.Contains("overrides Super.Siem.Enabled from Environment."));
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Closed")]
    public void ATamperedPolicyIsReportedWithoutItsAddressInBothModes(string mode)
    {
        _fixture.Machine["Super.Policy.FailMode"] = mode;
        _fixture.UseMachine();
        var parts = _fixture.Sign(PolicyFixture.Payload(new { })).Split('.');
        _fixture.Write($"{parts[0]}.{parts[1]}A.{parts[2]}");
        var failure = _job.Run(Workflow());
        var records = _job.Records.Select(record => SecurityTestData.Produced(record.GetRawText())).ToArray();
        var report = Assert.Single(records, record => record.Kind() == "policy.rejected");
        Assert.Equal("Reported", report.Outcome());
        Assert.NotNull(report.Text(Reason));
        Assert.Equal("file", report.Text(SecurityRecord.Prefix + "policy_source"));
        Assert.DoesNotContain(_fixture.File, report.GetRawText());
        Assert.Equal(mode == "Closed", report.GetProperty(SecurityRecord.Prefix + "policy_blocked").GetBoolean());
        if (mode == "Open")
        {
            Assert.Null(failure);
            Assert.Contains("run.completed", Kinds(records));
            return;
        }
        // The queue was written before the job failed, and nothing else left the machine.
        Assert.IsType<SuperAttachException>(failure);
        Assert.Single(records);
    }

    // The forwarder reads its settings when it is created. The attempt without a policy must not decide for the next one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetryStartsTheExtensionsWithThePolicyThatItFound(bool enabled)
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        RobotJob.Set("ENABLED", enabled ? "false" : "true");
        string type = typeof(SecurityEventForwarder).FullName!;
        var root = Workflow();
        root.Activities.Insert(0, new TryCatch
        {
            Try = new SuperInitialize(),
            Catches =
            {
                new Catch<SuperAttachException>
                {
                    Action = new ActivityAction<SuperAttachException>
                    {
                        Handler = new Do(() => _fixture.Publish(enabled ? new Dictionary<string, object> { ["Super.Siem.Enabled"] = true }
                            : new Dictionary<string, object> { ["Super.Extensions.ForbiddenExtensionTypes"] = new[] { type } }, version: 7))
                    }
                }
            }
        });
        // Send Security Event needs a forwarder.
        if (!enabled) root.Activities.RemoveAt(root.Activities.Count - 1);
        Assert.Null(_job.Run(root));
        var records = _job.Records.Select(record => SecurityTestData.Produced(record.GetRawText())).ToArray();
        if (enabled)
        {
            Assert.Contains("business", Kinds(records));
            Assert.Contains("run.completed", Kinds(records));
            Assert.All(records, record => Assert.Equal(7, record.GetProperty(PolicyVersion).GetInt64()));
        }
        else Assert.Equal(["policy.unavailable"], Kinds(records));
    }

    [Theory]
    [InlineData("Super.Siem.Activities.SecurityEventForwarder", 1)]
    [InlineData("Contoso.Other", 0)]
    [InlineData("asset:Missing", 0)]
    public void TheAllowListOfTheProjectAlsoCountsInABlockedRun(string allowed, int events)
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        _job.ProjectSettings["Super.Extensions.AllowedExtensionTypes"] = allowed;
        Assert.IsType<SuperAttachException>(_job.Run(Workflow()));
        Assert.Equal(events, _job.Records.Length);
    }

    private sealed class Do(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }

    [Fact]
    public void ARegisteredSinkReceivesThePolicyEventOnce()
    {
        _fixture.Write("replaced");
        var sink = new Receiver();
        Assert.Null(_job.Run(Workflow(), new SecurityEventForwarder(new SecuritySettings { Enabled = true, RegisteredSinks = true }), sink));
        Assert.Contains("run.completed", sink.Kinds);
        Assert.Single(sink.Kinds, "policy.rejected");
    }

    private sealed class Receiver : IActivityExtension, IRunRecordSink
    {
        internal List<string> Kinds { get; } = [];
        public string Name => "Policy receiver";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => Kinds.Add(SecurityTestData.Produced(record.Properties["Record"]).Kind());
    }

    // Without a folder on the Robot the switch and the requirement of the sample policy achieve nothing.
    [Fact]
    public void AForwarderWithoutADestinationIsAGap()
    {
        RobotJob.Set("FILE_DIRECTORY", null);
        _fixture.Write(_fixture.Sign(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "policy.json"))));
        Assert.Null(_job.Run(Workflow()));
        Assert.Contains("SecurityEventForwarder (extension_inactive)", Assert.Single(_job.Messages, line => line.Contains("SUPER-D037")));
        // The switch alone also asks for the forwarder.
        _job.Messages.Clear();
        _fixture.Publish(new Dictionary<string, object> { ["Super.Siem.Enabled"] = true }, version: 2, id: "contoso-production");
        Assert.Null(_job.Run(Workflow()));
        Assert.Contains("SecurityEventForwarder (extension_inactive)", Assert.Single(_job.Messages, line => line.Contains("SUPER-D037")));
    }

    // Registered sinks count as a destination only if there is one that takes records.
    [Theory]
    [InlineData(null, true)]
    [InlineData("on", false)]
    [InlineData("off", true)]
    [InlineData("disabled", true)]
    public void RegisteredSinksWithoutASinkAreAGap(string? sink, bool gap)
    {
        _fixture.Publish(new Dictionary<string, object> { ["Super.Siem.Enabled"] = true });
        if (sink == "disabled") Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", typeof(Destination).FullName);
        IActivityExtension forwarder = new SecurityEventForwarder(new SecuritySettings { Enabled = true, RegisteredSinks = true });
        Assert.Null(_job.Run(new Sequence { Activities = { new SuperInitialize() } },
            sink == null ? [forwarder] : [forwarder, new Destination { SinkName = sink == "off" ? null : "Records" }]));
        Assert.Equal(gap, _job.Messages.Any(line => line.Contains("SUPER-D037") && line.Contains("SecurityEventForwarder (extension_inactive)")));
    }

    private sealed class Destination : IActivityExtension, IRunRecordSink, ISinkExtension
    {
        public string Name => "Records";
        public string? SinkName { get; init; }
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) { }
    }

    [Fact]
    public void BrokenProjectSettingsDoNotHideThePolicy()
    {
        _fixture.Publish(new Dictionary<string, object>
        {
            ["Super.Siem.Enabled"] = true, ["Super.Extensions.CaptureOutputArguments"] = false,
            ["Super.Extensions.RequiredExtensionTypes"] = new[] { typeof(SecurityEventForwarder).FullName! }
        });
        // The policy fixes this value, so the run needs no other.
        _job.ProjectSettings["Super.Extensions.CaptureOutputArguments"] = "asset:Missing";
        Assert.Null(_job.Run(Workflow()));
        Assert.Contains("run.completed", Kinds(_job.Records));
        // Without the names nothing else may leave the machine.
        _job.ProjectSettings["Super.Extensions.SensitiveNames"] = "asset:Missing";
        int before = _job.Records.Length;
        Assert.Null(_job.Run(Workflow()));
        var gap = Assert.Single(_job.Records.Skip(before));
        SecurityTestData.Produced(gap.GetRawText());
        Assert.Equal(("policy.gap", "attach_failed", _job.Id.ToString()), (gap.Kind(), gap.Text(Reason), gap.Text(JobKey)));
    }

    [Fact]
    public void ARequiredExtensionThatIsMissingIsReportedByTheOnesThatRemain()
    {
        _fixture.Publish(new Dictionary<string, object>
        {
            ["Super.Extensions.RequiredExtensionTypes"] = new[] { "Contoso.Audit", typeof(SecurityEventForwarder).FullName! }
        });
        Assert.Null(_job.Run(Workflow()));
        var gap = Assert.Single(_job.Records, record => record.Kind() == "policy.gap");
        SecurityTestData.Produced(gap.GetRawText());
        Assert.Equal(("Contoso.Audit", "extension_missing"), (gap.Text(Subject), gap.Text(Reason)));
        // The operator can still turn the forwarder off. Then only the Robot log can say so.
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", typeof(SecurityEventForwarder).FullName);
        int before = _job.Records.Length;
        Assert.Null(_job.Run(Workflow()));
        Assert.Equal(before, _job.Records.Length);
        Assert.Contains(_job.Messages, line => line.Contains("SUPER-D037") && line.Contains("SecurityEventForwarder (extension_disabled)"));
    }
}
