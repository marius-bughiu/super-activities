using System.Activities.Statements;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

public sealed class TestProfileTests
{
    private const string Key = SuperExtensionsSettingKeys.TestProfile;
    private readonly StartedRuntime _host = (StartedRuntime)DispatchProxy.Create<IExecutorRuntime, StartedRuntime>();
    private string[] Warnings => [.. _host.Entries.Where(entry => entry.Level == TraceEventType.Warning).Select(entry => entry.Message)];

    private RunConfiguration Settings(object? project = null, string? environment = null, string? machine = null, string? input = null,
        string? disabled = null) =>
        new(new DictionarySettingsReader(project == null ? new() : new() { [Key] = project }), (IExecutorRuntime)(object)_host,
            inputs: input == null ? null : new() { [Key] = input },
            environment: name => name == "SUPER_EXTENSIONS_TEST_PROFILE" ? environment : name == "SUPER_DISABLED" ? disabled : null,
            machine: () => machine == null ? new Dictionary<string, string>() : new() { [Key] = machine });

    [Fact]
    public void ProjectSettingsTurnItOnWithOneWarning()
    {
        foreach (object value in new object[] { true, "true" })
        {
            _host.Entries.Clear();
            var settings = Settings(project: value);
            Assert.True(settings.TestProfile);
            Assert.True(settings.TestProfile);
            var warning = Assert.Single(Warnings);
            Assert.Contains("SUPER-D023", warning);
            Assert.Contains("not started by Studio", warning);
        }
    }

    [Theory]
    [InlineData("Studio", false)]
    [InlineData("StudioPro", false)]
    [InlineData("Orchestrator", true)]
    [InlineData("CommandLine", true)]
    public void AnotherStarterThanStudioIsNamedInTheWarning(string starter, bool named)
    {
        _host.Start(starter);
        Assert.True(Settings(project: true).TestProfile);
        Assert.Equal(named, Assert.Single(Warnings).Contains("not started by Studio"));
    }

    [Fact]
    public void ItIsOffWithoutASettingOrWithFalse()
    {
        Assert.False(Settings().TestProfile);
        Assert.False(Settings(project: false).TestProfile);
        Assert.False(Settings(project: true, disabled: "true").TestProfile);
        Assert.Empty(Warnings);
    }

    [Fact]
    public void AnotherSourceCannotTurnItOn()
    {
        RunConfiguration[] refused = [Settings(environment: "true"), Settings(machine: "true"), Settings(input: "true"), Settings(project: "yes")];
        Assert.All(refused, settings => Assert.False(settings.TestProfile));
        Assert.Equal(refused.Length, Warnings.Length);
        Assert.All(Warnings, warning => Assert.Contains("SUPER-D013", warning));
        Assert.All(Warnings, warning => Assert.Contains(Key + " stays off", warning));
    }

    [Fact]
    public void AProductionMachineCanTurnItOff()
    {
        Assert.False(Settings(project: true, machine: "false").TestProfile);
        using var fixture = new PolicyFixture();
        fixture.Publish(new Dictionary<string, object> { [Key] = false });
        fixture.UseMachine();
        Assert.False(new RunConfiguration(new DictionarySettingsReader(new() { [Key] = true })).TestProfile);
        Assert.False(Settings(project: true, environment: "false").TestProfile);
        Assert.False(Settings(project: true, input: "false").TestProfile);
        // Only the reports of the source that decided. None says that the profile is on.
        Assert.DoesNotContain(_host.Messages, message => message.Contains("SUPER-D023") || message.Contains("SUPER-D013"));
    }

    [Fact]
    public void ARunWithoutATestActivityStillLogsIt()
    {
        var root = new Sequence { Activities = { new SuperInitialize() } };
        SuperExtensions.Clear();
        _host.Settings = new DictionarySettingsReader(new() { [Key] = true });
        var invoker = new System.Activities.WorkflowInvoker(root);
        invoker.Extensions.Add((IExecutorRuntime)(object)_host);
        invoker.Invoke(TimeSpan.FromSeconds(15));
        Assert.Contains("SUPER-D023", Assert.Single(Warnings, warning => warning.Contains("test profile")));
    }

    [Fact]
    public void StudioShowsTheSwitchAsOff()
    {
        var service = new StubSettingsService();
        SuperExtensionsDesignRegistration.Register(service);
        var setting = Assert.IsType<SingleValueEditorDescription<bool>>(service.Settings.Single(one => one.Key == Key));
        Assert.False(setting.DefaultValue);
    }

    public class StartedRuntime : RecordingExecutorRuntime
    {
        internal void Start(string initiatedBy)
        {
            JobInformation = DispatchProxy.Create<IRunningJobInformation, Starter>();
            ((Starter)(object)JobInformation).Name = initiatedBy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            args is [ExecutorFeatureKeys.RunningJobInformationV2] ? JobInformation != null : base.Invoke(method, args);
    }

    public class Starter : DispatchProxy
    {
        internal string Name { get; set; } = "";
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "get_" + nameof(IRunningJobInformation.InitiatedBy) ? Name
                : method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
