#pragma warning disable SUPEREXP001 // Exercise the policy that an embedding host can supply.
using System.Reflection;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Core.Activities;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Siem.Activities.Tests;

public sealed class SecuritySettingsTests : IDisposable
{
    private readonly DirectoryInfo _folder = SecurityFileTests.TemporaryFolder();
    private readonly RecordingExecutorRuntime _robot =
        (RecordingExecutorRuntime)DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();

    public void Dispose() => _folder.Delete(recursive: true);

    private SecuritySettings Read(Dictionary<string, string>? machine = null, Dictionary<string, string>? environment = null,
        Dictionary<string, string>? workflow = null, IConfigurationPolicy? policy = null)
    {
        Dictionary<string, string> Keys(Dictionary<string, string>? values, Func<string, string> name) =>
            values?.ToDictionary(pair => name(SecuritySettings.Prefix + pair.Key), pair => pair.Value) ?? [];
        var variables = Keys(environment, RunConfiguration.Variable);
        var runtime = (IExecutorRuntime)(object)_robot;
        var settings = new RunConfiguration(runtime: runtime, inputs: Keys(workflow, key => key), policy: policy,
            environment: name => variables.GetValueOrDefault(name), machine: () => Keys(machine, key => key));
        using var scope = new RuntimeScope(runtime, settings);
        return SecuritySettings.Read(settings);
    }

    private Dictionary<string, string> Operator(params (string Name, string Value)[] values)
    {
        var result = new Dictionary<string, string> { ["Enabled"] = "true", ["File.Directory"] = _folder.FullName };
        foreach (var (name, value) in values) result[name] = value;
        return result;
    }

    private int Warnings => _robot.Messages.Count(message => message.Contains("SUPER-D014"));

    [Fact]
    public void NothingIsRecordedUntilTheOperatorTurnsItOn()
    {
        Assert.Same(SecuritySettings.Off, Read());
        Assert.Same(SecuritySettings.Off, Read(environment: new() { ["Enabled"] = "false", ["File.Directory"] = _folder.FullName }));
        Assert.Same(SecuritySettings.Off, Read(environment: new() { ["File.Directory"] = _folder.FullName }));
        Assert.Equal(0, Warnings);

        var forwarder = new SecurityEventForwarder();
        Assert.Equal(WorkflowEvents.None, forwarder.Subscriptions);
        Assert.False(forwarder.CapturesArguments);
        Assert.False(forwarder.AppliesTo(new GetRobotCredential()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheMachineFileAndTheEnvironmentCanEnableEverySetting(bool environment)
    {
        var values = Operator(("File.MaxFiles", "10000"), ("File.RetentionDays", "3650"), ("RegisteredSinks", "True"),
            ("CaptureInputs", "true"), ("Properties", "Region, OrderNumber"),
            ("ActivityMap", """{"Contoso.Activities.Upload":"http.request"}"""));
        var settings = environment ? Read(environment: values) : Read(machine: values);

        Assert.True(settings.Enabled);
        Assert.Single(settings.Destinations);
        Assert.True(settings.RegisteredSinks);
        Assert.True(settings.CaptureInputs);
        Assert.Equal(["OrderNumber", "Region"], settings.Properties.Order());
        Assert.Equal("http.request", settings.Map.Classify("Contoso.Activities.Upload"));
        Assert.Equal(0, Warnings);
    }

    [Fact]
    public void ADestinationAloneKeepsInputsAndRegisteredSinksOff()
    {
        var settings = Read(environment: Operator());
        Assert.True(settings.Enabled);
        Assert.Single(settings.Destinations);
        Assert.False(settings.RegisteredSinks);
        Assert.False(settings.CaptureInputs);
        Assert.Empty(settings.Properties);
        Assert.Same(SecurityActivityMap.Default, settings.Map);

        var sinks = Read(environment: new() { ["Enabled"] = "true", ["RegisteredSinks"] = "true" });
        Assert.True(sinks.Enabled);
        Assert.Empty(sinks.Destinations);
    }

    // Only one of the two can work on any system. The other one stays in the list, so that a test reports it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachFurtherDestinationHasASwitchAndTakesOnlyRunsByDefault(bool environment)
    {
        Dictionary<string, string> values = new()
        {
            ["Enabled"] = "true", ["EventLog.Enabled"] = "true", ["StandardOutput.Enabled"] = "true", ["StandardOutput.AllEvents"] = "true"
        };
        var settings = environment ? Read(environment: values) : Read(machine: values);
        Assert.True(settings.Enabled);
        Assert.Equal([(false, true), (true, false)], settings.Destinations.Select(destination => (destination.AllEvents, destination.Traced)));
        Assert.Equal([true, OperatingSystem.IsWindows()], settings.Destinations.Select(destination => destination.Open == null));
        Assert.Equal(OperatingSystem.IsWindows() ? 2 : 1, Warnings);

        values["EventLog.Enabled"] = values["StandardOutput.Enabled"] = "false";
        Assert.Same(SecuritySettings.Off, environment ? Read(environment: values) : Read(machine: values));
    }

    [Fact]
    public void AWorkflowCanNeitherAuthorizeOutputNorHideTheOperatorsChoice()
    {
        var wanted = Operator(("RegisteredSinks", "true"), ("CaptureInputs", "true"),
            ("File.MaxFiles", "1"), ("File.RetentionDays", "1"), ("EventLog.Enabled", "true"), ("StandardOutput.Enabled", "true"));
        Assert.Same(SecuritySettings.Off, Read(workflow: wanted));

        var settings = Read(machine: Operator(), workflow: new()
        {
            ["Enabled"] = "false", ["File.Directory"] = "elsewhere", ["RegisteredSinks"] = "true",
            ["CaptureInputs"] = "true", ["File.MaxFiles"] = "none", ["File.RetentionDays"] = "none",
            ["EventLog.Enabled"] = "true", ["StandardOutput.Enabled"] = "none"
        });
        Assert.True(settings.Enabled);
        Assert.Single(settings.Destinations);
        Assert.False(settings.RegisteredSinks);
        Assert.False(settings.CaptureInputs);
        Assert.Equal(0, Warnings);
    }

    [Fact]
    public void AProjectCanOnlyClassifyItsStepsAndNameItsProperties()
    {
        var settings = Read(machine: Operator(), workflow: new()
        {
            ["ActivityMap"] = """{"UiPath.Core.Activities.StartProcess":"off"}""", ["Properties"] = "Region"
        });
        Assert.True(settings.Enabled);
        Assert.Null(settings.Map.Classify("UiPath.Core.Activities.StartProcess"));
        Assert.Equal("credential.read", settings.Map.Classify("UiPath.Core.Activities.GetRobotCredential"));
        Assert.Equal(["Region"], settings.Properties);
        // Windows has no empty variables, so the guide suggests a comma to accept no names.
        Assert.Empty(Read(environment: Operator(("Properties", ",")), workflow: new() { ["Properties"] = "Region" }).Properties);
        Assert.Equal(0, Warnings);
    }

    [Theory]
    [InlineData("Enabled", "yes")]
    [InlineData("RegisteredSinks", "1")]
    [InlineData("CaptureInputs", "")]
    [InlineData("File.Directory", "relative/private-canary")]
    [InlineData("File.Directory", "")]
    [InlineData("File.Directory", "//server/private-canary")]
    [InlineData("File.MaxFiles", "0")]
    [InlineData("File.MaxFiles", "10001")]
    [InlineData("File.MaxFiles", " 5")]
    [InlineData("File.RetentionDays", "3651")]
    [InlineData("File.RetentionDays", "-1")]
    [InlineData("EventLog.Enabled", "canary")]
    [InlineData("EventLog.AllEvents", "canary")]
    [InlineData("StandardOutput.Enabled", "1")]
    [InlineData("StandardOutput.AllEvents", "")]
    public void AnInvalidOperatorSettingTurnsTheForwarderOffWithoutDisclosingIt(string name, string value)
    {
        Assert.Same(SecuritySettings.Off, Read(environment: Operator((name.Replace("AllEvents", "Enabled"), "true"), (name, value))));
        Assert.Equal(1, Warnings);
        Assert.DoesNotContain(_robot.Messages, message => message.Contains("canary") || message.Contains(_folder.Name));
    }

    // A project can set both of these. Its mistake must not turn off what the operator enabled.
    [Theory]
    [InlineData("Properties", "private canary")]
    [InlineData("Properties", "asset:Missing-canary")]
    [InlineData("ActivityMap", "asset:Missing-canary")]
    [InlineData("Properties", "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q")]
    [InlineData("ActivityMap", "[]")]
    [InlineData("ActivityMap", """{"private-canary":"http.request"}""")]
    [InlineData("ActivityMap", """{"Private.Canary\ud800":"http.request"}""")]
    public void AnInvalidMapOrPropertyListFallsBackWithoutDisclosingIt(string name, string value)
    {
        var valid = Operator(("Properties", "Region"), ("ActivityMap", """{"UiPath.Core.Activities.MoveFile":"off"}"""));
        foreach (bool environment in new[] { false, true })
        {
            _robot.Messages.Clear();
            var values = new Dictionary<string, string>(valid) { [name] = value };
            var settings = environment ? Read(environment: values) : Read(machine: valid, workflow: new() { [name] = value });
            Assert.True(settings.Enabled);
            Assert.Single(settings.Destinations);
            // The other setting still applies.
            Assert.Equal(name == "Properties" ? [] : ["Region"], settings.Properties);
            Assert.Equal(name == "Properties" ? null : "file.move", settings.Map.Classify("UiPath.Core.Activities.MoveFile"));
            Assert.Single(_robot.Messages, message => message.Contains("SUPER-D014") && message.Contains(SecuritySettings.Prefix + name));
            Assert.DoesNotContain(_robot.Messages, message => message.Contains("canary", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void AMapThatThePolicyRejectsFallsBackToo()
    {
        var settings = Read(environment: Operator(("Properties", "Region"), ("ActivityMap", """{"Company.Upload":"http.request"}""")),
            policy: new Reject(SecuritySettings.Prefix + "ActivityMap"));
        Assert.True(settings.Enabled);
        Assert.Same(SecurityActivityMap.Default, settings.Map);
        Assert.Equal(["Region"], settings.Properties);
        Assert.Equal(1, Warnings);
    }

    [Fact]
    public void EnablingWithoutADestinationOrAgainstThePolicyStaysOff()
    {
        Assert.Same(SecuritySettings.Off, Read(environment: new() { ["Enabled"] = "true" }));
        Assert.Equal(1, Warnings);
        Assert.Same(SecuritySettings.Off, Read(environment: Operator(), policy: new Reject(SecuritySettings.Prefix + "File.Directory")));
        Assert.Equal(2, Warnings);
    }

    // The other Splunk settings have the same rule. SplunkTests covers values that are wrong.
    [Theory]
    [InlineData("Url")]
    [InlineData("Token")]
    [InlineData("Index")]
    [InlineData("Compress")]
    [InlineData("Acknowledge")]
    public void APolicyThatRejectsASplunkSettingCostsOnlySplunk(string name)
    {
        var values = Operator(("Splunk.Url", "https://splunk.example.org:8088"), ("Splunk.Token", "synthetic-token"), ("Splunk.Index", "security"),
            ("Splunk.Compress", "true"), ("Splunk.Acknowledge", "true"));
        var settings = Read(environment: values);
        Assert.Equal([true, true], settings.Destinations.Select(destination => destination.Open != null));
        Assert.Equal(0, Warnings);

        settings = Read(environment: values, policy: new Reject(SplunkSettings.Prefix + name));
        Assert.True(settings.Enabled);
        // The delivery test still reports the missing destination.
        Assert.Equal([true, false], settings.Destinations.Select(destination => destination.Open != null));
        Assert.Contains("Splunk gets no security events", Assert.Single(_robot.Messages, message => message.Contains("SUPER-D014")));
        Assert.DoesNotContain(_robot.Messages, message => message.Contains("synthetic-token") || message.Contains("example.org"));
    }

    private sealed class Reject(string key) : IConfigurationPolicy
    {
        public bool Allows(string name, ConfigurationValue value) => name != key;
    }
}
