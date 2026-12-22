using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Security;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class CompatibilityConfigurationTests : IDisposable
{
    private readonly Observer _observer = new();
    private readonly IExecutorRuntime _runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
    private readonly Dictionary<string, object> _settings = new();

    public CompatibilityConfigurationTests()
    {
        SuperExtensions.Clear();
        SuperExtensions.Register(_observer);
        ((RecordingExecutorRuntime)(object)_runtime).Settings = new DictionarySettingsReader(_settings);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SUPER_EXTENSIONS_MAX_VALUE_LENGTH", null);
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", null);
        SuperExtensions.Clear();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualAttachUsesTheResolvedSettingsBeforeAnyInitializer(bool provider)
    {
        Environment.SetEnvironmentVariable("SUPER_EXTENSIONS_MAX_VALUE_LENGTH", "17");
        _settings[SuperExtensionsSettingKeys.MaxValueLength] = 50;
        _settings[SuperExtensionsSettingKeys.FailureThreshold] = 3;
        _settings[SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"probe","milestone":"picked"}]""";
        var attach = Invoke(provider);
        Assert.Equal(provider, attach.Provider);
        Assert.Equal(3, attach.Threshold);
        var observation = Assert.Single(_observer.Seen);
        Assert.Same(attach.Settings, observation.Settings);
        Assert.Equal(17, observation.Length);
        Assert.Equal("picked", observation.Milestone);
    }

    [Theory]
    [InlineData(false, SuperExtensionsSettingKeys.FailureThreshold)]
    [InlineData(true, SuperExtensionsSettingKeys.FailureThreshold)]
    [InlineData(false, SuperExtensionsSettingKeys.MaxValueLength)]
    [InlineData(true, SuperExtensionsSettingKeys.MaxValueLength)]
    public void MissingAssetDoesNotActivateAnObserverWithDefaultSettings(bool provider, string key)
    {
        _settings[key] = "asset:Missing";
        var attach = Invoke(provider);
        Assert.Null(attach.Provider);
        Assert.Empty(_observer.Seen);
    }

    [Fact]
    public void InitializerCanSupplyMissingAssetAfterManualAttachFailed()
    {
        _settings[SuperExtensionsSettingKeys.MaxValueLength] = "asset:Limit";
        var attach = Invoke(provider: true, retry: true);
        Assert.Null(attach.Provider);
        Assert.Equal(19, Assert.Single(_observer.Seen).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualAttachHonorsTheDisabledTypeList(bool provider)
    {
        Environment.SetEnvironmentVariable("SUPER_DISABLED_EXTENSIONS", typeof(Observer).FullName);
        Assert.Equal(provider, Invoke(provider).Provider);
        Assert.Empty(_observer.Seen);
    }

    [Fact]
    public void RepeatedFallbackInitializersKeepTheSameSettingsAndCredentials()
    {
        using var credential = new System.Net.NetworkCredential("", "synthetic").SecurePassword;
        var first = new BindWithInputs(new() { ["Example.Region"] = "test" }, new() { ["Example.Credential"] = credential });
        var second = new BindWithInputs();
        var root = new Sequence
        {
            Activities = { first, second, new WriteMessage { Message = "after" } }
        };
        new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(15));
        Assert.Equal(SuperAttachPath.Reflection, AttachStatusStore.Last!.Path);
        Assert.Same(first.Reader, second.Reader);
        Assert.True(second.Reader!.TryGetValue("Example.Region", out string region));
        Assert.Equal("test", region);
#pragma warning disable SUPEREXP001
        Assert.Equal("synthetic", second.Reader.Resolve("Example.Credential", secret: true)?.GetValue());
#pragma warning restore SUPEREXP001
        Assert.Same(second.Reader, Assert.Single(_observer.Seen).Settings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedFallbackInitializationPausesAManuallyAttachedDispatcher(bool retry)
    {
        var failed = new BindWithInputs(new() { [SuperExtensionsSettingKeys.FailureThreshold] = "asset:Missing" });
        var root = new Sequence
        {
            Activities = { new Attach(), failed, new WriteMessage { Message = "paused" } }
        };
        if (retry)
        {
            root.Activities.Add(new BindWithInputs(new() { [SuperExtensionsSettingKeys.MaxValueLength] = "33" }));
            root.Activities.Add(new WriteMessage { Message = "resumed" });
        }
        new WorkflowInvoker(root).Invoke(TimeSpan.FromSeconds(15));
        Assert.Equal(retry ? SuperAttachState.Attached : SuperAttachState.Failed, AttachStatusStore.Last!.State);
        if (retry) Assert.Equal(33, Assert.Single(_observer.Seen).Length);
        else Assert.Empty(_observer.Seen);
        Assert.True(failed.Reader!.Failed);
    }

    // Older hosts can lack both the default tracking provider and the workflow
    // service for configuration. Exercise exactly that registration path.
    private sealed class BindWithInputs(Dictionary<string, string>? inputs = null,
        Dictionary<string, SecureString>? credentials = null) : CodeActivity
    {
        internal RunConfiguration? Reader { get; private set; }
        protected override void Execute(CodeActivityContext context)
        {
            Assert.Null(context.GetExtension<RunConfigurationState>());
            SuperInitialize.Bind(context, default, inputs, credentials);
            Reader = Assert.IsType<RunConfiguration>(SuperExtensions.SettingsForRun(context));
        }
    }

    [Fact]
    public void ManualAttachLeavesAnExistingHostRegistrationAlone()
    {
        var attach = new Attach();
        var root = new Sequence { Activities = { attach, new WriteMessage { Message = "host" } } };
        var settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.MaxValueLength] = 23 });
        new WorkflowInvoker(root).UseSuperExtensions(root, [_observer], captureArguments: false, projectSettings: settings)
            .Invoke(TimeSpan.FromSeconds(30));
        Assert.False(attach.CapturesArguments);
        Assert.Equal(23, Assert.Single(_observer.Seen).Length);
    }

    private Attach Invoke(bool provider, bool retry = false)
    {
        var attach = new Attach();
        var root = new Sequence { Activities = { attach, new WriteMessage { DisplayName = "probe", Message = "before" } } };
        if (retry)
        {
            root.Activities.Add(new SuperInitialize
            {
                Configuration = new InArgument<Dictionary<string, string>>(_ =>
                    new Dictionary<string, string> { { "Limit", "19" } })
            });
            root.Activities.Add(new WriteMessage { DisplayName = "probe", Message = "after" });
        }
        else if (provider)
        {
            // Metadata installs the early provider even though this branch never executes.
            root.Activities.Add(new If { Condition = false, Then = new SuperInitialize() });
        }
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_runtime);
        invoker.Invoke(TimeSpan.FromSeconds(30));
        return attach;
    }

    private sealed class Attach : CodeActivity
    {
        internal bool? Provider { get; private set; }
        internal bool? CapturesArguments { get; private set; }
        internal int? Threshold { get; private set; }
        internal IActivitiesSettingsReader? Settings { get; private set; }

        protected override void Execute(CodeActivityContext context)
        {
            SuperExtensions.AttachToCurrentWorkflow(context, captureArguments: true);
            var dispatcher = SuperExtensions.TryDispatcherFor(context);
            Provider = dispatcher?.IsProvider;
            CapturesArguments = dispatcher?.CapturesArguments;
            Threshold = dispatcher?.Failures.Threshold;
            Settings = SuperExtensions.SettingsForRun(context);
        }
    }

    private sealed class Observer : IActivityExtension
    {
        public string Name => "Compatibility observer";
        public List<(IActivitiesSettingsReader? Settings, int Length, string? Milestone)> Seen { get; } = new();
        public bool AppliesTo(Activity activity) => activity is WriteMessage;
        public void OnActivityClosed(ExtensionExecutionContext context) =>
            Seen.Add((SuperExtensions.CurrentSettings, context.Redaction.MaxLength, context.Settings.Milestone));
    }
}
