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
    internal static readonly string[] Private = ["SuperSecurityTest", "localhost:8080", "whoami", "example.invalid", "Security event test",
        "This step", GetRobotCredential.DefaultUser, GetRobotCredential.DefaultSecret];
    private readonly RobotJob _job = new();
    private static Activity? _sample;

    public void Dispose() => _job.Dispose();

    // Compile the expressions only once. On Arm64 the Visual Basic compiler that UiPath pins can rarely
    // throw a NullReferenceException, because its threads read a shared field without a barrier.
    internal static Activity Sample() => _sample ??= Load();

    // The process of samples/security-events with inert stand-ins in place of the four UiPath assemblies.
    private static Activity Load()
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
        Assert.Equal(Everything, records.Select(record => record.Kind()));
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

    internal static readonly string[] Everything =
        ["run.started", "credential.read", "http.request", "process.start", "mail.send", "run.completed"];
    private static readonly string[] Steps = ["credential.read", "http.request", "process.start", "mail.send"];

    // Each of these project settings removes records. The second run has the variables of docs/security-events.md.
    [Theory]
    [InlineData(SiemSettingKeys.ActivityMap, """{"UiPath.Core.Activities.StartProcess":"off"}""", "process.start")]
    [InlineData(SuperExtensionsSettingKeys.ActivityRules, """[{"displayName":"Read *","level":"Off"}]""", "credential.read")]
    [InlineData(SuperExtensionsSettingKeys.VolumePolicy, """{"exclude":["UiPath.Web.*"]}""", "http.request")]
    [InlineData(SuperExtensionsSettingKeys.AllowedExtensionTypes, "Company.OtherExtension", "everything")]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, "{", "everything", true)]
    public void TheEnvironmentStopsAProjectFromRemovingRecords(string key, string value, string removed, bool logged = false)
    {
        _job.ProjectSettings[key] = value;
        Assert.Null(_job.Run(Sample()));
        Assert.Equal(removed == "everything" ? [] : Everything.Where(kind => kind != removed), _job.Records.Select(record => record.Kind()));
        // Every run logs a startup line and a summary. Of these settings, only a failed attachment adds a warning.
        var codes = _job.Messages.SelectMany(message => Regex.Matches(message, "SUPER-D[0-9]+")).Select(code => code.Value)
            .Except(["SUPER-D001", "SUPER-D016"]).ToArray();
        Assert.Equal(logged, codes.Contains("SUPER-D004"));
        Assert.Equal(logged, codes.Length > 0);

        string block = Regex.Match(Guide, "^```text\n(SUPER_SIEM_ACTIVITY_MAP=.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value;
        var variables = block.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('=', 2)).ToArray();
        Assert.Contains(variables, variable => variable[0] == RunConfiguration.Variable(key));
        try
        {
            foreach (var variable in variables) Environment.SetEnvironmentVariable(variable[0], variable[1]);
            if (_job.Output.Exists) _job.Output.Delete(recursive: true);
            Assert.Null(_job.Run(Sample()));
            Assert.Equal(Everything, _job.Records.Select(record => record.Kind()));
        }
        finally
        {
            foreach (var variable in variables) Environment.SetEnvironmentVariable(variable[0], null);
        }
    }

    // The guide names this as a gap that the variables above do not close. An operator can only fail the job.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMissingAssetInAnyOtherSettingStopsTheForwarderAndCanFailTheJob(bool failJob)
    {
        string variable = RunConfiguration.Variable(SuperExtensionsSettingKeys.FailJobOnAttachFailure);
        _job.ProjectSettings[SuperExtensionsSettingKeys.FailureThreshold] = "asset:Missing";
        try
        {
            if (failJob) Environment.SetEnvironmentVariable(variable, "true");
            Assert.Equal(failJob, _job.Run(Sample()) != null);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
        Assert.Empty(_job.Records);
        Assert.Contains(_job.Messages, message => message.Contains("SUPER-D004"));
    }

    // These settings serve the project's own extensions or hold a mistake.
    [Theory]
    [InlineData(SiemSettingKeys.Properties, "not valid")]
    [InlineData(SiemSettingKeys.Properties, "asset:Missing")]
    [InlineData(SiemSettingKeys.ActivityMap, "[]")]
    [InlineData(SiemSettingKeys.ActivityMap, "asset:Missing")]
    [InlineData(SuperExtensionsSettingKeys.SensitiveNames, "Record,service.name,host.name,user.name")]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, """{"mode":"drop","patterns":["security"]}""")]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, """{"allowListOnly":true}""")]
    public void OtherProjectSettingsKeepEveryRecordAndItsOrigin(string key, string value)
    {
        _job.ProjectSettings[key] = value;
        Assert.Null(_job.Run(Sample()));
        Assert.Equal(Everything, _job.Records.Select(record => record.Kind()));
        Assert.All(_job.Records, record => Assert.Equal(("Sample process", Environment.MachineName, Environment.UserName),
            (record.Text(ServiceName), record.Text(HostName), record.Text("user.name"))));
        Assert.All(_job.Records.Where(record => Steps.Contains(record.Kind())), record => Assert.NotNull(record.Text(ActivityClrType)));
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
                Activities =
                {
                    new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle }, new GetRobotCredential(),
                    SecurityActivityTests.Send("AccessApproved", results), SecurityActivityTests.Test(results)
                }
            }));
            Assert.Equal([false, false], results);
            Assert.False(_job.Output.Exists);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }
}
