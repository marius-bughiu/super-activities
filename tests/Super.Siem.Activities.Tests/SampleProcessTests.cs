using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using UiPath.Core.Activities;
using UiPath.Mail.SMTP.Activities;
using UiPath.Web.Activities.Http;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class SampleProcessTests : IDisposable
{
    // Every text that the sample's steps read, send or start.
    private static readonly string[] Private = ["SuperSecurityTest", "localhost:8080", "whoami", "example.invalid", "Security event test",
        "This step", GetRobotCredential.DefaultUser, GetRobotCredential.DefaultSecret];
    private readonly RobotJob _job = new();

    public void Dispose() => _job.Dispose();

    // Run samples/security-events with inert stand-ins in place of the four UiPath assemblies.
    private static Activity Sample()
    {
        string xaml = Regex.Replace(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "siem", "Main.xaml")),
            @"(?<=;assembly=)UiPath\.\w+\.Activities", typeof(GetRobotCredential).Assembly.GetName().Name!);
        using var text = new StringReader(xaml);
        return ActivityXamlServices.Load(text, new ActivityXamlServicesSettings { CompileExpressions = true });
    }

    [Fact]
    public void EachClassifiedStepAndTheRunProduceOneAttributedRecord()
    {
        Assert.Null(_job.Run(Sample()));

        var records = _job.Records;
        Assert.Equal(["run.started", "credential.read", "http.request", "process.start", "mail.send", "run.completed"],
            records.Select(record => record.Kind()));
        Assert.Equal(["Started", "Closed", "Closed", "Closed", "Closed", "Closed"], records.Select(record => record.Outcome()));
        Assert.Equal([null, typeof(GetRobotCredential).FullName, typeof(NetHttpRequest).FullName, typeof(StartProcess).FullName,
            typeof(SendMail).FullName, null], records.Select(record => record.Text(ActivityClrType)));
        Assert.Equal([6, 3, 4, 1, 4, 6], records.Select(record => record.GetProperty(Security + "category_uid").GetInt32()));
        Assert.Distinct(records.Select(record => record.Text(Security + "id")));
        Assert.Single(records.Select(record => record.Text(WorkflowInstanceId)).Distinct());
        Assert.All(records, record =>
        {
            Assert.Equal(_job.Id.ToString("D"), record.Text(JobKey));
            Assert.Equal(_job.Id.ToString("N"), record.Text(TraceId));
            Assert.Equal("Sample process", record.Text(ServiceName));
            Assert.Equal("1.2.3", record.Text(ServiceVersion));
            Assert.Equal(Environment.MachineName, record.Text(HostName));
            Assert.Equal(Environment.UserName, record.Text("user.name"));
        });
        Assert.All(records.Where(record => record.Text(ActivityClrType) != null), record =>
        {
            Assert.False(string.IsNullOrEmpty(record.Text(ActivityId)));
            Assert.False(string.IsNullOrEmpty(record.Text(ActivityInstanceId)));
            Assert.False(string.IsNullOrEmpty(record.Step()));
            Assert.True(record.GetProperty(ActivityDurationMs).GetDouble() >= 0);
        });
        // The asset name is an argument value too. It needs the operator's consent.
        Assert.All(Private, text => Assert.DoesNotContain(records, record => record.GetRawText().Contains(text)));
        Assert.Contains(_job.Messages, message => message.Contains("SecurityFile") && message.Contains("SUPER-D016"));
        Assert.DoesNotContain(_job.Messages, message => message.Contains("SUPER-D008") || message.Contains("SUPER-D009") ||
            message.Contains("SUPER-D014"));
    }

    [Fact]
    public void ConsentAddsOnlyTheAssetNameUnlessARuleListsAnotherInput()
    {
        RobotJob.Set("CAPTURE_INPUTS", "true");
        Assert.Null(_job.Run(Sample()));

        var records = _job.Records;
        Assert.Equal(6, records.Length);
        var inputs = records.SelectMany(record => record.EnumerateObject()).Where(field => field.Name.StartsWith(ArgumentPrefix));
        var asset = Assert.Single(inputs);
        Assert.Equal((ArgumentPrefix + "AssetName", Private[0]), (asset.Name, asset.Value.GetString()));
        Assert.All(Private.Skip(1), text => Assert.DoesNotContain(records, record => record.GetRawText().Contains(text)));
    }

    [Fact]
    public void TheGuidesRulesAddTheInputsThatTheyList()
    {
        string[] Inputs(string rules)
        {
            using var job = new RobotJob();
            RobotJob.Set("CAPTURE_INPUTS", "true");
            job.ProjectSettings[SuperExtensionsSettingKeys.ActivityRules] = rules;
            Assert.Null(job.Run(Sample()));
            return [.. job.Records.SelectMany(record => record.EnumerateObject().Where(field => field.Name.StartsWith(ArgumentPrefix))
                .Select(field => $"{record.Kind()} {field.Name[ArgumentPrefix.Length..]}={field.Value}"))];
        }

        string example = GuideExamples()[0];
        string[] others = ["http.request RequestUrl=http://localhost:8080/", @"process.start FileName=C:\Windows\System32\whoami.exe"];
        Assert.Equal([$"credential.read AssetName={Private[0]}", .. others], Inputs(example));
        // Without the last rule no rule matches the credential, so even its asset name is left out.
        var rules = JsonNode.Parse(example)!.AsArray();
        rules.RemoveAt(rules.Count - 1);
        Assert.Equal(others, Inputs(rules.ToJsonString()));
    }

    [Fact]
    public void AProjectCanHideItsStepsUnlessTheEnvironmentDecides()
    {
        _job.ProjectSettings[SiemSettingKeys.ActivityMap] = """{"UiPath.Core.Activities.StartProcess":"off"}""";
        _job.ProjectSettings[SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"Read *","level":"Off"}]""";
        _job.ProjectSettings[SuperExtensionsSettingKeys.VolumePolicy] = """{"exclude":["UiPath.Web.*"]}""";
        Assert.Null(_job.Run(Sample()));
        Assert.Equal(["run.started", "mail.send", "run.completed"], _job.Records.Select(record => record.Kind()));

        // The values that docs/security-events.md recommends.
        (string Name, string Value)[] variables = [("SUPER_SIEM_ACTIVITY_MAP", "{}"), ("SUPER_EXTENSIONS_ACTIVITY_RULES", "[]"),
            ("SUPER_EXTENSIONS_VOLUME_POLICY", "{}")];
        try
        {
            foreach (var (name, value) in variables)
            {
                Assert.Contains($"`{name}={value}`", Guide);
                Environment.SetEnvironmentVariable(name, value);
            }
            _job.Output.Delete(recursive: true);
            Assert.Null(_job.Run(Sample()));
            Assert.Equal(6, _job.Records.Length);
        }
        finally
        {
            foreach (var (name, _) in variables) Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void AJobWithoutTheOperatorsSettingsWritesNothing()
    {
        ClearOperatorSettings();
        Assert.Null(_job.Run(Sample()));
        Assert.False(_job.Output.Exists);
    }

    // The initializer in an existing project selects no additional events. Losing the run records is
    // visible in its log, but a failed action must still be recorded.
    [Fact]
    public void ActionsAreRecordedWithoutTheAdditionalEvents()
    {
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new GetRobotCredential(), new StartProcess { Error = new InvalidOperationException("private") } }
        };
        Assert.IsType<InvalidOperationException>(_job.Run(root));

        var records = _job.Records;
        Assert.Equal(["credential.read Closed", "process.start Faulted"], records.Select(record => record.Kind() + " " + record.Outcome()));
        Assert.Null(records[1].Text(ExceptionType));
        Assert.Contains(_job.Messages, message => message.Contains("SUPER-D010"));
    }

    [Fact]
    public void AWorkflowCannotEnableTheForwarderItself()
    {
        ClearOperatorSettings();
        var inputs = new Dictionary<string, string>
        {
            ["Super.Siem.Enabled"] = "true", ["Super.Siem.File.Directory"] = _job.Output.FullName
        };
        Assert.Null(_job.Run(new Sequence
        {
            Activities =
            {
                new SuperInitialize { Configuration = new InArgument<Dictionary<string, string>>(_ => inputs) },
                new GetRobotCredential()
            }
        }));
        Assert.False(_job.Output.Exists);
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.Siem.Activities.SecurityEventForwarder")]
    public void TheOperationsSwitchesOverrideAnEnabledForwarder(string variable, string value)
    {
        Environment.SetEnvironmentVariable(variable, value);
        try
        {
            var results = new List<bool>();
            Assert.Null(_job.Run(new Sequence
            {
                Activities = { Sample(), SecurityActivityTests.Send("AccessApproved", results), SecurityActivityTests.Test(results) }
            }));
            Assert.Equal([false, false], results);
            Assert.False(_job.Output.Exists);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }
}
