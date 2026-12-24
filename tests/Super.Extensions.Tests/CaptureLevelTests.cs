using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using System.Text;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;
using static Super.Extensions.ActivityTelemetryLevel;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

#pragma warning disable SUPEREXP001 // The asset provider is experimental.
public sealed class CaptureLevelTests
{
    private const string Key = SuperExtensionsSettingKeys.CaptureLevel;
    private const string Variable = "SUPER_EXTENSIONS_CAPTURE_LEVEL";
    private const string Rules = SuperExtensionsSettingKeys.ActivityRules;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)_runtime;
    private string[] Warnings => [.. Host.Entries.Where(entry => entry.Level == TraceEventType.Warning).Select(entry => entry.Message)];

    private RunConfiguration Settings(Dictionary<string, string>? machine = null, string? environment = null,
        Dictionary<string, object>? project = null, Dictionary<string, string>? inputs = null, IConfigurationPolicy? policy = null,
        RunConfigurationState? state = null) =>
        new(new DictionarySettingsReader(project ?? new()), _runtime, inputs: inputs, policy: policy, state: state,
            environment: name => name == Variable ? environment : null, machine: () => machine ?? new());

    // Columns follow the table in docs/capture-level.md from the lowest to the highest precedence.
    [Theory]
    [InlineData(Inherit, Inherit, Inherit, Inherit, Inherit)]
    [InlineData(Errors, Inherit, Inherit, Inherit, Errors)]
    [InlineData(Errors, Span, Inherit, Inherit, Span)]
    [InlineData(Span, Off, Inherit, Inherit, Off)]
    [InlineData(Errors, Span, Summary, Inherit, Summary)]
    [InlineData(Off, Inherit, SpanWithArguments, Inherit, SpanWithArguments)]
    [InlineData(Inherit, Inherit, Inherit, Errors, Errors)]
    [InlineData(Span, Inherit, Inherit, Errors, Errors)]
    [InlineData(Off, SpanWithArguments, Inherit, Errors, Errors)]
    [InlineData(Off, Off, SpanWithArguments, Errors, Errors)]
    [InlineData(Span, Off, Inherit, Errors, Off)]
    [InlineData(Span, Span, Summary, Errors, Summary)]
    public void TheHighestSourceWinsAndOnlyTheLimitCapsIt(ActivityTelemetryLevel rule, ActivityTelemetryLevel scope,
        ActivityTelemetryLevel process, ActivityTelemetryLevel limit, ActivityTelemetryLevel expected) =>
        Assert.Equal(expected, new CaptureLevels(process, limit).Select(rule, scope));

    [Fact]
    public void TheOverrideFollowsTheSharedOrderOfSources()
    {
        Dictionary<string, object> project = new() { [Key] = "Off" };
        Dictionary<string, string> machine = new() { [Key] = "Summary" }, inputs = new() { [Key] = " Errors " };
        Assert.Equal(new(Span, Inherit), Settings(machine, "Span", project, inputs).CaptureLevels);
        Assert.Equal(new(Errors, Inherit), Settings(machine, null, project, inputs).CaptureLevels);
        Assert.Equal(new(Summary, Inherit), Settings(machine, null, project).CaptureLevels);
        Assert.Equal(new(Off, Inherit), Settings(null, null, project).CaptureLevels);
        Assert.Equal(CaptureLevels.None, Settings().CaptureLevels);
        // A process can cancel the project's value without choosing another level.
        Assert.Equal(CaptureLevels.None, Settings(null, " ", project).CaptureLevels);
        Assert.Empty(Warnings);
    }

    [Fact]
    public void OnlyTheMachineFileCanSetTheLimit()
    {
        var everywhere = new RunConfiguration(
            new DictionarySettingsReader(new() { [CaptureLevels.LimitKey] = "Off", [CaptureLevels.RequiredKey] = "true" }), _runtime,
            inputs: new() { [CaptureLevels.LimitKey] = "Off", [CaptureLevels.RequiredKey] = "true" },
            environment: name => name == Variable ? "Span" :
                name == RunConfiguration.Variable(CaptureLevels.LimitKey) ? "Off" : null,
            machine: () => new Dictionary<string, string>());
        Assert.Equal(new(Span, Inherit), everywhere.CaptureLevels);
        // A process cannot raise its own limit either.
        var limited = Settings(new() { [CaptureLevels.LimitKey] = "Errors" }, "Span+Arguments");
        Assert.Equal(Errors, limited.CaptureLevels.Select(Inherit, Inherit));
        limited.EnsureValid();
    }

    [Fact]
    public void AnAssetSuppliesTheLevelWithoutWithholdingUnrelatedDiagnostics()
    {
        var settings = new RunConfiguration(runtime: _runtime, provider: new Asset("Errors"),
            environment: _ => null, inputs: new() { [Key] = "asset:Capture" },
            machine: () => new Dictionary<string, string>());
        Assert.Equal(new(Errors, Inherit), settings.CaptureLevels);
        Assert.Equal("Errors occurred.", settings.Scrub("Errors occurred."));
        Assert.Empty(Warnings);
    }

    private sealed class Asset(string value) : IConfigurationAssetProvider
    {
        public string? GetValue(string name) => value;
    }

    [Theory]
    [InlineData("asset:private-name", "Span")]
    [InlineData("private-text", "Span")]
    [InlineData("errors", "Span")]
    [InlineData("private-text", "asset:private-name")]
    [InlineData("private-text", null)]
    public void AnUnreadableOverrideKeepsTheProjectSettingAndWarnsOnce(string value, string? project)
    {
        var settings = Settings(environment: value, project: project == null ? null : new() { [Key] = project });
        if (value.StartsWith("asset:"))
            settings = Settings(project: new() { [Key] = project! }, inputs: new() { [Key] = value });
        var policy = CapturePolicy.Create(settings, null, _runtime);
        _ = settings.CaptureLevels;
        Assert.Equal(project == "Span" ? Span : Inherit, policy.Rules.For(new Sequence()).Level);
        settings.EnsureValid();
        var warning = Assert.Single(Warnings);
        Assert.Contains("Cannot read the capture level override", warning);
        Assert.Contains("[SUPER-D013]", warning);
        Assert.All(Host.Messages, message => Assert.DoesNotContain("private-", message));
    }

    [Theory]
    [InlineData("Off", "Span+Arguments", Off)]
    [InlineData("verbose", "Span", Span)]
    [InlineData("asset:private-name", "Errors", Errors)]
    [InlineData(" ", "Span", Inherit)]
    public void AnUnreadableOverrideUsesTheMachineDefaultBeforeTheProject(string machine, string project, ActivityTelemetryLevel expected)
    {
        var settings = Settings(new() { [Key] = machine }, "private-text", new() { [Key] = project });
        Assert.Equal(new(expected, Inherit), settings.CaptureLevels);
        settings.EnsureValid();
        Assert.Single(Warnings);
    }

    [Fact]
    public void AnUnreadableOverrideUsesALoadedFileBeforeTheProject()
    {
        var layers = new ConfigurationLayers();
        layers.Defaults[Key] = new("Errors", ConfigurationSource.BaseFile);
        var state = new RunConfigurationState();
        var project = Settings(environment: "private-text", project: new() { [Key] = "Span+Arguments" }, state: state);
        state.Current = project;
        // A host reads the settings before Load Configuration runs. The second failure is no news.
        Assert.Equal(new(SpanWithArguments, Inherit), project.CaptureLevels);
        Assert.Equal(new(Errors, Inherit), project.WithLayers(layers, state, null, null).CaptureLevels);
        Assert.Single(Warnings);
    }

    // A veto must not look like an unreadable value, which would read the project setting around the policy.
    [Theory]
    [InlineData(null, null, "Span+Arguments", "Span+Arguments")]
    [InlineData("Span+Arguments", null, "Off", "Span+Arguments")]
    [InlineData("private-text", null, "Span+Arguments", "Span+Arguments")]
    [InlineData("private-text", "Span+Arguments", "Off", "Span+Arguments")]
    [InlineData("Span", null, "Off", "throw")]
    public void AVetoedLevelFailsTheConfigurationAndTriesNoOtherSource(string? environment, string? machine, string project, string veto)
    {
        var settings = Settings(machine == null ? null : new() { [Key] = machine }, environment, new() { [Key] = project }, policy: new Veto(veto));
        Assert.Equal(new(Off, Off), settings.CaptureLevels);
        Assert.True(settings.Failed);
        Assert.Equal("Configuration policy rejected a setting.", Assert.Throws<ConfigurationFailure>(settings.EnsureValid).Message);
        Assert.Empty(Warnings);
        Assert.All(Host.Messages, message => Assert.DoesNotContain("private-", message));
    }

    // The rest of the run can read a level again under another variable name.
    [Theory]
    [InlineData("Span", true)]
    [InlineData("Errors", false)]
    public void ALaterVetoOfTheLevelFailsTheConfigurationToo(string level, bool fails)
    {
        var settings = new RunConfiguration(null, _runtime, policy: new Veto("Span"),
            environment: name => name == "CUSTOM_LEVEL" ? level : null, machine: () => new Dictionary<string, string>());
        Assert.Equal(CaptureLevels.None, settings.CaptureLevels);
        if (fails) Assert.Throws<ConfigurationFailure>(() => settings.Resolve(Key, environmentVariable: "CUSTOM_LEVEL"));
        else Assert.Equal(level, settings.Resolve(Key, environmentVariable: "CUSTOM_LEVEL")!.GetValue());
        Assert.Equal((fails, false), (settings.Failed, settings.AwaitsLevel));
    }

    [Theory]
    [InlineData(null, "Span", true)]
    [InlineData("private-text", "Span", true)]
    // The machine file is invalid, or a policy rejects the level. Load Configuration can change neither.
    [InlineData("Errors", "unknown", false)]
    [InlineData("Span", "Span", false)]
    public void ARunThatLacksOnlyItsLevelCanStillConnect(string? level, string limit, bool connects)
    {
        var settings = Settings(new() { [CaptureLevels.RequiredKey] = "true", [CaptureLevels.LimitKey] = limit }, level,
            new() { ["Orders.Url"] = "asset:private-name" }, policy: new Veto("Span"));
        Assert.Equal(new(Off, Off), settings.CaptureLevels);
        Assert.Equal((true, connects), (settings.Failed, settings.AwaitsLevel));
        if (!connects) Assert.Throws<ConfigurationFailure>(() => OutboundHttp.Resolve(settings));
        else
        {
            Assert.NotNull(OutboundHttp.Resolve(settings));
            // Any other failure is final.
            Assert.Throws<ConfigurationFailure>(() => settings.Resolve("Orders.Url"));
            Assert.False(settings.AwaitsLevel);
            Assert.Throws<ConfigurationFailure>(() => OutboundHttp.Resolve(settings));
        }
    }

    [Fact]
    public void APolicyThatAllowsTheDefaultLeavesTheFallbackAlone()
    {
        var settings = Settings(environment: "private-text", project: new() { [Key] = "Errors" }, policy: new Veto("Span+Arguments"));
        Assert.Equal(new(Errors, Inherit), settings.CaptureLevels);
        settings.EnsureValid();
        Assert.Single(Warnings);
    }

    [Theory]
    [InlineData("Span+Arguments", false)]
    [InlineData("Off", true)]
    public void AVetoedLevelReachesNoExtension(string vetoed, bool emitted)
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new WriteMessage { DisplayName = "Step", Message = "x" } } };
        Host.Settings = new DictionarySettingsReader(new() { [Key] = "Span+Arguments" });
        var probe = new Levels();
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [probe]);
        invoker.Extensions.Add(_runtime);
        invoker.Extensions.Add(new Veto(vetoed));
        invoker.Invoke(Timeout);
        Assert.Equal(emitted, probe.Emitted.Contains("Step"));
    }

    private sealed class Veto(string level) : IConfigurationPolicy
    {
        public bool Allows(string key, ConfigurationValue value) =>
            key != Key || (level == "throw" ? throw new InvalidOperationException("private-detail") : value.GetValue() != level);
    }

    [Theory]
    [InlineData(null, "private-text", Inherit)]
    [InlineData("Errors", "private-text", Errors)]
    [InlineData("Errors", null, Errors)]
    [InlineData(null, null, Inherit)]
    public void ProjectSettingsThatCannotBeReadCostOnlyTheLevel(string? machine, string? environment, ActivityTelemetryLevel expected)
    {
        var settings = new RunConfiguration(new Unreadable(), _runtime, environment: name => name == Variable ? environment : null,
            machine: () => new Dictionary<string, string>(machine == null ? [] : [new(Key, machine)]));
        Assert.Equal(new(expected, Inherit), settings.CaptureLevels);
        // A workflow that asks for the level gets an error, but its telemetry continues.
        if (environment == null) Assert.Throws<ConfigurationFailure>(() => settings.Resolve(Key));
        settings.EnsureValid();
        Assert.Contains("Cannot read the capture level override", Assert.Single(Warnings));
        Assert.All(Host.Messages, message => Assert.DoesNotContain("private-", message));
    }

    [Theory]
    [InlineData(CaptureLevels.LimitKey, "verbose", "Span")]
    [InlineData(CaptureLevels.LimitKey, "", null)]
    [InlineData(CaptureLevels.RequiredKey, "yes", "Span")]
    [InlineData(CaptureLevels.RequiredKey, "true", null)]
    [InlineData(CaptureLevels.RequiredKey, "true", " ")]
    [InlineData(CaptureLevels.RequiredKey, "true", "verbose")]
    [InlineData(CaptureLevels.RequiredKey, "true", "asset:private-name")]
    public void AnInvalidLimitOrAMissingRequiredOverrideFailsTheConfiguration(string key, string value, string? level)
    {
        var settings = Settings(new() { [key] = value }, project: level == null ? null : new() { [Key] = level });
        Assert.Equal(new(Off, Off), settings.CaptureLevels);
        Assert.True(settings.Failed);
        var error = Assert.Throws<ConfigurationFailure>(settings.EnsureValid);
        Assert.DoesNotContain("private-", error.Message);
        Assert.DoesNotContain("verbose", error.Message);
        Assert.Empty(Warnings);
    }

    [Fact]
    public void ARequiredOverrideAppliesFromAnySource()
    {
        var settings = Settings(new() { [CaptureLevels.RequiredKey] = "True" }, "Errors");
        Assert.Equal(new(Errors, Inherit), settings.CaptureLevels);
        settings.EnsureValid();
    }

    [Fact]
    public void AnUnreadableMachineFileCannotPassForAMissingLimit()
    {
        // Both switches come from the environment, so nothing else reads the file first.
        var settings = new RunConfiguration(new DictionarySettingsReader(new()), _runtime,
            environment: name => name switch { "SUPER_DISABLED" => "false", "SUPER_DISABLED_EXTENSIONS" => "", Variable => "Span", _ => null },
            machine: () => throw new InvalidOperationException("private-path"));
        Assert.Equal(new(Off, Off), settings.CaptureLevels);
        Assert.Throws<ConfigurationFailure>(settings.EnsureValid);
    }

    [Theory]
    [InlineData(Rules, "private-text")]
    [InlineData(SuperExtensionsSettingKeys.VolumePolicy, "private-text")]
    public void NeitherOverrideNorScopeRevealsWhatUnreadableRulesHide(string key, string value)
    {
        var policy = CapturePolicy.Create(Settings(environment: "Span+Arguments", project: new() { [key] = value }), null, _runtime);
        var settings = policy.Rules.For(new Sequence(), Span);
        Assert.False(settings.ShouldEmit(ActivityStates.Faulted));
        Assert.False(settings.AllowsArgument("Text"));
    }

    [Fact]
    public void AHigherLevelNeverAddsArgumentsThatARuleLeavesOut()
    {
        var policy = CapturePolicy.Create(Settings(environment: "Span+Arguments", project: new()
        {
            [Rules] = """[{"displayName":"Pay","level":"Errors","milestone":"Payment"},{"displayName":"Post","arguments":["Total"]}]"""
        }), null, _runtime);
        var pay = policy.Rules.For(new Sequence { DisplayName = "Pay" });
        Assert.Equal(("Payment", SpanWithArguments), (pay.Milestone, pay.Level));
        Assert.False(pay.AllowsArgument("Total"));
        var post = policy.Rules.For(new Sequence { DisplayName = "Post" });
        Assert.True(post.AllowsArgument("Total"));
        Assert.False(post.AllowsArgument("Card"));
        // Repeated records reuse the settings of a level.
        Assert.Same(pay, policy.Rules.For(new Sequence { DisplayName = "Pay" }));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Off", "")]
    [InlineData(" Span+Arguments ", "")]
    [InlineData("asset:Capture", "")]
    [InlineData("asset: ", "Choose")]
    [InlineData("Verbose", "Choose")]
    public void StudioValidatesTheOverride(string value, string error)
    {
        var service = new StubSettingsService();
        SuperExtensionsDesignRegistration.Register(service);
        var editor = Assert.Single(service.Settings.OfType<UiPath.Studio.Activities.Api.Settings.SingleValueEditorDescription<string>>(),
            item => item.Key == Key);
        Assert.StartsWith(error, editor.Validate(value));
        Assert.Equal(error.Length == 0, editor.Validate(value).Length == 0);
    }

    // The value lives outside the package, as a process or job variable in Orchestrator does.
    [Fact]
    public void ChangingTheVariableAppliesToTheNextRunOfTheSameWorkflow()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new WriteMessage { DisplayName = "Step", Message = "x" } } };
        Host.Settings = new DictionarySettingsReader(new() { [Key] = "Off" });
        List<bool> captured = [];
        try
        {
            foreach (var level in new[] { null, "Span", "Off", "Span" })
            {
                Environment.SetEnvironmentVariable(Variable, level);
                var probe = new Levels();
                var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [probe]);
                invoker.Extensions.Add(_runtime);
                invoker.Invoke(Timeout);
                captured.Add(probe.Emitted.Contains("Step"));
            }
        }
        finally { Environment.SetEnvironmentVariable(Variable, null); }
        Assert.Equal([false, true, false, true], captured);
        Assert.Empty(Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("asset:private-name")]
    public void AnUnreadableOverrideLogsOneWarningInARun(string? project)
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new WriteMessage { DisplayName = "Step", Message = "x" } } };
        Host.Settings = new DictionarySettingsReader(project == null ? new() : new() { [Key] = project });
        var probe = new Levels();
        try
        {
            if (project == null) Environment.SetEnvironmentVariable(Variable, "private-text");
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [probe]);
            invoker.Extensions.Add(_runtime);
            invoker.Invoke(Timeout);
        }
        finally { Environment.SetEnvironmentVariable(Variable, null); }
        Assert.Contains("Step", probe.Emitted);
        Assert.Contains("capture level override", Assert.Single(Warnings));
        Assert.All(Host.Messages, message => Assert.DoesNotContain("private-", message));
    }

    [Theory]
    [InlineData("""{"Super.Extensions.CaptureLevelLimit":"Errors"}""", true)]
    [InlineData("""{"Super.Extensions.CaptureLevelLimit":"nonsense"}""", false)]
    [InlineData("""{"Super.Extensions.CaptureLevelRequired":true}""", false)]
    public void TheMachineFileLimitsOrFailsARealBinding(string json, bool attached)
    {
        var scope = new Scope { Level = SpanWithArguments, Body = new WriteMessage { DisplayName = "Step", Message = "x" } };
        var root = new Sequence { Activities = { new SuperInitialize(), scope } };
        Host.Settings = new DictionarySettingsReader(new());
        var probe = new Levels();
        try
        {
            MachineConfiguration.Source = () => new MemoryStream(Encoding.UTF8.GetBytes(json));
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [probe]);
            invoker.Extensions.Add(_runtime);
            invoker.Invoke(Timeout);
        }
        finally { MachineConfiguration.Source = MachineConfiguration.EmptySource; }
        Assert.DoesNotContain("Step", probe.Emitted);
        Assert.Equal(attached, probe.Seen.TryGetValue("Step", out var level) && level == Errors);
    }

    [Fact]
    public async Task AScopeKeepsItsLevelAfterASuspendedWorkflowResumes()
    {
        var store = new MemoryInstanceStore();
        var scope = new Scope
        {
            Level = Off,
            Body = new Sequence { Activities = { new WaitForSignal(), new WriteMessage { DisplayName = "Inside", Message = "x" } } }
        };
        var root = new Sequence { Activities = { scope, new WriteMessage { DisplayName = "After", Message = "x" } } };
        var id = await Run(root, store, null);
        var probe = new Levels();
        await Run(root, store, id, probe);
        Assert.Equal((Off, Inherit), (probe.Seen["Inside"], probe.Seen["After"]));
    }

    private static async Task<Guid> Run(Activity root, MemoryInstanceStore store, Guid? resume, params IActivityExtension[] extensions)
    {
        var app = new WorkflowApplication(root) { InstanceStore = store }.UseSuperExtensions(root, extensions);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Unloaded = _ => unloaded.TrySetResult();
        if (resume is { } id)
        {
            app.Load(id, Timeout);
            app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout);
        }
        else
        {
            app.Run(Timeout);
            await idle.Task.WaitAsync(Timeout);
            app.Unload(Timeout);
        }
        await unloaded.Task.WaitAsync(Timeout);
        return app.Id;
    }

    private sealed class Unreadable : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            value = default!;
            return key == Key ? throw new InvalidOperationException("private-path") : false;
        }
    }

    // Stands in for Set Capture Level, which lives in the Diagnostics package.
    private sealed class Scope : NativeActivity, ICaptureLevelScope
    {
        public ActivityTelemetryLevel Level { get; init; }
        public Activity Body { get; init; } = null!;
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    private sealed class Levels : IActivityExtension
    {
        internal Dictionary<string, ActivityTelemetryLevel> Seen { get; } = [];
        internal List<string> Emitted { get; } = [];
        public string Name => "Levels";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => false;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Seen[context.Activity.Name] = context.Settings.Level;
            if (context.Settings.ShouldEmit(context.State)) Emitted.Add(context.Activity.Name);
        }
    }
}
