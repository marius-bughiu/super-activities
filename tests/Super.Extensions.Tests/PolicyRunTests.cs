using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Text.Json;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using static Super.Extensions.ActivityTelemetryLevel;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

/// <summary>What the policy does to a whole workflow with Super Initialize.</summary>
public sealed class PolicyRunTests : IDisposable
{
    private const string E = "Super.Extensions.";
    private readonly PolicyFixture _fixture = new();
    private readonly RecordingExtension _recording = new();
    private readonly PolicySink _sink = new();
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private readonly List<SuperStatus> _status = [];

    public PolicyRunTests()
    {
        SuperExtensions.Clear();
        _fixture.UseMachine();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        SuperExtensions.Clear();
        _fixture.Dispose();
    }

    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)(object)_runtime;
    private string[] Lines(string code) => [.. Host.Messages.Where(line => line.Contains(code))];

    /// <summary>Records every security record with the policy that its run context names.</summary>
    internal sealed class PolicySink : IActivityExtension, ISecurityRecordSink
    {
        internal List<IReadOnlyDictionary<string, object?>> Records { get; } = [];
        public string Name => "Policy sink";
        public Type DeclaringType => typeof(PolicySink);
        public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";
        public bool AppliesTo(Activity activity) => false;
        public IReadOnlyList<ExtensionPropertyDefinition> Properties => [];
        public void OnActivityStarted(ExtensionExecutionContext context) { }
        public void OnActivityClosed(ExtensionExecutionContext context) { }
        internal bool Active { get; set; } = true;
        internal Action? Offered { get; set; }
        bool ISecurityRecordSink.Enabled => true;
        bool ISecurityRecordSink.IsActive(ExtensionDispatchTrackingParticipant owner) => Active;
        bool ISecurityRecordSink.TryOffer(RunContext run, SecurityRecord record)
        {
            Offered?.Invoke();
            Records.Add(JsonSerializer.Deserialize<Dictionary<string, object?>>(record.Build()!.Properties["Record"])!);
            return true;
        }
    }

    private Exception? Run(Dictionary<string, object>? project = null)
    {
        Host.Settings = new DictionarySettingsReader(project ?? new());
        SuperExtensions.Register(_recording);
        SuperExtensions.Register(_sink);
        var status = new Variable<SuperStatus>();
        var invoker = new WorkflowInvoker(new Sequence
        {
            Variables = { status },
            Activities =
            {
                new SuperInitialize(),
                new WriteMessage { DisplayName = "Greet", Message = new InArgument<string>("hi") },
                new GetSuperStatus { Status = status },
                new InvokeMethod { TargetObject = new InArgument<List<SuperStatus>>(_ => _status), MethodName = nameof(_status.Add), Parameters = { new InArgument<SuperStatus>(status) } }
            }
        });
        invoker.Extensions.Add(_runtime);
        return Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(30)));
    }

    private static string? Field(IReadOnlyDictionary<string, object?> record, string name) => record.GetValueOrDefault(name)?.ToString();

    [Fact]
    public void TheStartupLineAndTheStatusNameThePolicy()
    {
        _fixture.Publish(new Dictionary<string, object> { [E + "CaptureOutputArguments"] = false }, version: 12);
        Assert.Null(Run());
        var status = Assert.Single(_status);
        Assert.Equal(("central", 12, null), (status.PolicyId, status.PolicyVersion, status.PolicyProblem));
        Assert.Equal(64, status.PolicySha256!.Length);
        Assert.Contains(Host.Messages, line => line.Contains("status=Attached") && line.Contains($"policy=central/12 policySha256={status.PolicySha256}"));
        Assert.NotEmpty(_recording.Events);
        Assert.Empty(_sink.Records);
    }

    [Fact]
    public void AnOpenRunContinuesWithAWarningAndAnEvent()
    {
        _fixture.Write("replaced");
        Assert.Null(Run());
        Assert.NotEmpty(_recording.Events);
        Assert.Equal("malformed", Assert.Single(_status).PolicyProblem);
        Assert.Single(Lines("SUPER-D036"));
        var record = Assert.Single(_sink.Records);
        Assert.Equal(CentralPolicy.RejectedKind, Field(record, SecurityRecord.Name));
        Assert.Equal("malformed", Field(record, SecurityRecord.Prefix + "policy_reason"));
        Assert.Equal("none", Field(record, SecurityRecord.Prefix + "policy_applied"));
        Assert.False(record.ContainsKey(TelemetryConventions.PolicyId));
    }

    [Fact]
    public void AClosedRunSendsOnlyThePolicyEventAndFailsTheJob()
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        var failure = Run();
        Assert.IsType<SuperAttachException>(failure);
        Assert.Contains("There is no valid policy (unreachable)", failure.Message);
        Assert.Contains(Host.Messages, line => line.Contains("the operator permits no run without the policy"));
        Assert.Empty(_recording.Events);
        Assert.Empty(_status);
        var record = Assert.Single(_sink.Records);
        Assert.Equal((CentralPolicy.UnavailableKind, "True"),
            (Field(record, SecurityRecord.Name), Field(record, SecurityRecord.Prefix + "policy_blocked")));
    }

    // The one event of a blocked run still goes to the destination that the project configured.
    [Fact]
    public void ABlockedRunReportsWithTheSettingsOfTheProject()
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        const string Name = "Super.AppInsights.ConnectionString";
        string? seen = null;
        _sink.Offered = () => SuperExtensions.CurrentSettings!.TryGetValue(Name, out seen);
        Assert.IsType<SuperAttachException>(Run(new() { [Name] = "of the project" }));
        Assert.Equal(CentralPolicy.UnavailableKind, Field(Assert.Single(_sink.Records), SecurityRecord.Name));
        Assert.Equal("of the project", seen);
    }

    // Settings of the project that nobody can read must not stop the event.
    [Theory]
    [InlineData(E + "RedactionPolicy", "{")]
    [InlineData(E + "SensitiveNames", "asset:Missing")]
    [InlineData(E + "VolumePolicy", "asset:Missing")]
    public void ABlockedRunReportsDespiteOtherMistakes(string key, string value)
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        var failure = Assert.IsType<SuperAttachException>(Run(new() { [key] = value }));
        Assert.Contains("There is no valid policy (unreachable)", failure.Message);
        Assert.Equal(CentralPolicy.UnavailableKind, Field(Assert.Single(_sink.Records), SecurityRecord.Name));
    }

    [Fact]
    public void TheCachedPolicyIsNamedInTheEventAboutTheStore()
    {
        _fixture.Publish(new Dictionary<string, object>(), version: 3);
        Assert.Null(Run());
        File.Delete(_fixture.File);
        SuperExtensions.Clear();
        Assert.Null(Run());
        var record = Assert.Single(_sink.Records);
        Assert.Equal((CentralPolicy.UnavailableKind, "cached", "central", "3"), (Field(record, SecurityRecord.Name),
            Field(record, SecurityRecord.Prefix + "policy_applied"), Field(record, TelemetryConventions.PolicyId), Field(record, TelemetryConventions.PolicyVersion)));
        Assert.Contains(Host.Messages, line => line.Contains("policy=central/3") && line.Contains("policyProblem=unreachable"));
    }

    [Fact]
    public void EveryPartThatARunCannotApplyIsAGap()
    {
        string disabled = typeof(RecordingExtension).FullName!, present = typeof(PolicySink).FullName!;
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", disabled);
        _fixture.Publish(new Dictionary<string, object>
        {
            [E + "RequiredExtensionTypes"] = new[] { disabled, "Contoso.Missing", present },
            [E + "FutureSetting"] = true, ["bad name"] = 1, [E + "MaxValueLength"] = "long"
        });
        Assert.Null(Run());
        Assert.Empty(_recording.Events);
        (string?, string?)[] expected = [(E + "FutureSetting", "unknown_setting"), ("invalid_name", "unknown_setting"), (E + "MaxValueLength", "invalid_value"),
            ("Contoso.Missing", "extension_missing"), (disabled, "extension_disabled")];
        Assert.Equal(expected, _sink.Records.Select(record =>
            (Field(record, SecurityRecord.Prefix + "policy_subject"), Field(record, SecurityRecord.Prefix + "policy_reason"))));
        Assert.All(_sink.Records, record => Assert.Equal(CentralPolicy.GapKind, Field(record, SecurityRecord.Name)));
        var warning = Assert.Single(Lines("SUPER-D037"));
        Assert.All(expected, gap => Assert.Contains($"{gap.Item1} ({gap.Item2})", warning));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Super.Extensions.Tests.RecordingExtension")]
    public void AForbiddenTypeNeverRunsAndTheLogSaysSo(string? allowed)
    {
        _fixture.Publish(new Dictionary<string, object> { [E + "ForbiddenExtensionTypes"] = new[] { typeof(RecordingExtension).FullName! } });
        Assert.Null(Run(allowed == null ? null : new() { [E + "AllowedExtensionTypes"] = allowed }));
        Assert.Empty(_recording.Events);
        Assert.Empty(_sink.Records);
        Assert.Contains($"overrides {E}AllowedExtensionTypes.", Assert.Single(Lines("SUPER-D038")));
    }

    [Fact]
    public void ARequiredTypeJoinsTheListOfTheProjectAndTheLogSaysSo()
    {
        string required = typeof(PolicySink).FullName!;
        _fixture.Publish(new Dictionary<string, object> { [E + "RequiredExtensionTypes"] = new[] { required } });
        var run = new RunConfiguration(new DictionarySettingsReader(new() { [E + "AllowedExtensionTypes"] = "Contoso.Other" }), _runtime);
        Assert.Equal(["Contoso.Other", required], SuperExtensionsSettings.ReadAllowedExtensionTypes(run)!.Order());
        Assert.Contains($"overrides {E}AllowedExtensionTypes.", Assert.Single(Lines("SUPER-D038")));
        // Nothing to report if the project agrees or has no list.
        Host.Messages.Clear();
        run = new(new DictionarySettingsReader(new() { [E + "AllowedExtensionTypes"] = required }), _runtime);
        Assert.Equal([required], SuperExtensionsSettings.ReadAllowedExtensionTypes(run)!);
        Assert.Null(SuperExtensionsSettings.ReadAllowedExtensionTypes(new RunConfiguration(new DictionarySettingsReader(new()), _runtime)));
        Assert.Empty(Lines("SUPER-D038"));
    }

    [Fact]
    public void ASwitchWhoseExtensionIsMissingAndARequiredTypeThatIsOffAreGaps()
    {
        _sink.Active = false;
        _fixture.Publish(new Dictionary<string, object>
        {
            ["Super.Siem.Enabled"] = true, ["Super.AppInsights.Enabled"] = true, ["Super.OpenTelemetry.Enabled"] = true,
            ["Super.Diagnostics.RunSummary.Enabled"] = true, [E + "RequiredExtensionTypes"] = new[] { typeof(PolicySink).FullName! }
        });
        Assert.Null(Run());
        Assert.Equal([("Super.AppInsights.Activities.AppInsightsActivityExtension", "extension_missing"),
            ("Super.Diagnostics.Activities.RunSummaryExtension", "extension_missing"), (typeof(PolicySink).FullName, "extension_inactive"),
            ("Super.OpenTelemetry.Activities.OpenTelemetryExtension", "extension_missing"),
            ("Super.Siem.Activities.SecurityEventForwarder", "extension_missing")],
            _sink.Records.Select(record => (Field(record, SecurityRecord.Prefix + "policy_subject"), Field(record, SecurityRecord.Prefix + "policy_reason")!))
                .OrderBy(gap => gap.Item1, StringComparer.Ordinal));
        Assert.Single(Lines("SUPER-D037"));
    }

    // A project that breaks its own settings must not get rid of the policy without a trace.
    [Theory]
    [InlineData("Open", E + "RedactionPolicy", "{")]
    [InlineData("Open", E + "SensitiveNames", "asset:Missing")]
    [InlineData("Open", E + "AllowedExtensionTypes", "asset:Missing")]
    [InlineData("Closed", E + "VolumePolicy", "asset:Missing")]
    public void ARunThatCannotAttachReportsThatThePolicyDoesNotApply(string mode, string key, string value)
    {
        _fixture.Machine["Super.Policy.FailMode"] = mode;
        _fixture.UseMachine();
        _fixture.Publish(new Dictionary<string, object> { [E + "CaptureOutputArguments"] = false, [E + "RequiredExtensionTypes"] = new[] { typeof(PolicySink).FullName! } });
        var failure = Run(new() { [key] = value });
        Assert.Equal(mode == "Closed", failure is SuperAttachException);
        Assert.Equal(mode == "Closed", Host.Messages.Any(line => line.Contains("permits no run without the policy")));
        Assert.Empty(_recording.Events);
        Assert.Contains("does not apply to this run", Assert.Single(Lines("SUPER-D037")));
        var record = Assert.Single(_sink.Records);
        Assert.Equal((CentralPolicy.GapKind, "attach_failed", null, "none", mode == "Closed" ? "True" : "False", "central"),
            (Field(record, SecurityRecord.Name), Field(record, SecurityRecord.Prefix + "policy_reason"), Field(record, SecurityRecord.Prefix + "policy_subject"),
            Field(record, SecurityRecord.Prefix + "policy_applied"), Field(record, SecurityRecord.Prefix + "policy_blocked"), Field(record, TelemetryConventions.PolicyId)));
    }

    [Fact]
    public void APolicyCanBlockARunThatCannotAttachWithoutTheHelpOfTheOperator()
    {
        _fixture.Publish(new Dictionary<string, object> { [E + "FailJobOnAttachFailure"] = true, [E + "RequiredExtensionTypes"] = new[] { typeof(PolicySink).FullName! } });
        Assert.IsType<SuperAttachException>(Run(new() { [E + "RedactionPolicy"] = "{" }));
        Assert.Equal("True", Field(Assert.Single(_sink.Records), SecurityRecord.Prefix + "policy_blocked"));
    }

    [Fact]
    public void WithoutAPolicyAFailedAttachReportsNothingMore()
    {
        MachineConfiguration.Source = MachineConfiguration.EmptySource;
        Assert.Null(Run(new() { [E + "RedactionPolicy"] = "{" }));
        Assert.Empty(_sink.Records);
        Assert.Empty(Lines("SUPER-D037"));
    }

    [Fact]
    public void TurningSuperOffStaysPossibleAndIsReported()
    {
        _fixture.Machine["Super.Policy.FailMode"] = "Closed";
        _fixture.UseMachine();
        Environment.SetEnvironmentVariable("SUPER_DISABLED", "true");
        Assert.Null(Run());
        Assert.Empty(_sink.Records);
        Assert.Contains("SUPER_DISABLED", Assert.Single(Lines("SUPER-D037")));
        Assert.False(_fixture.Cache.Exists);
    }

    [Fact]
    public void RulesOfThePolicyCapTheRulesOfTheProjectForEachActivity()
    {
        _fixture.Publish(new Dictionary<string, object>
        {
            [E + "ActivityRules"] = new object[]
            {
                new { displayName = "Pay*", level = "Errors" },
                new { displayName = "Look up", arguments = new[] { "Message" } }
            }
        });
        var run = new RunConfiguration(new DictionarySettingsReader(new()
        {
            [E + "ActivityRules"] = """
                [{"displayName":"Pay invoice","level":"Span+Arguments","arguments":["Message"]},
                 {"displayName":"Look up","level":"Span+Arguments","arguments":["Message","Text"]},
                 {"displayName":"Other","level":"Span+Arguments","arguments":["Text"]}]
                """
        }), _runtime);
        var rules = CapturePolicy.Create(run, null, _runtime).Rules;
        ActivitySettings For(string name, ActivityTelemetryLevel scope = Inherit) => rules.For(new WriteMessage { DisplayName = name }, scope);

        Assert.Equal(Errors, For("Pay invoice").Level);
        Assert.False(For("Pay invoice").AllowsArgument("Message", false));
        // A scope cannot lift the cap either.
        Assert.Equal(Errors, For("Pay invoice", SpanWithArguments).Level);
        Assert.Equal(Off, For("Pay invoice", Off).Level);
        Assert.Equal(Errors, For("Payroll").Level);
        Assert.True(For("Look up").AllowsArgument("Message", false));
        Assert.False(For("Look up").AllowsArgument("Text", false));
        Assert.True(For("Other").AllowsArgument("Text", false));
        Assert.Single(Lines("SUPER-D038"));
    }

    [Fact]
    public void TheMachineFileThatNobodyCanReadStopsNoOtherRun()
    {
        MachineConfiguration.Source = () => throw new IOException("private path");
        Assert.Null(Run());
        Assert.Empty(_recording.Events);
        Assert.DoesNotContain(Host.Messages, line => line.Contains("private path"));
        // docs/security/host-hardening.md tells the operator to alert on this text.
        Assert.Contains(Lines("SUPER-D004"), line => line.Contains("Cannot read trusted machine configuration"));
    }
}
