using System.Activities;
using System.Activities.Statements;
using System.Activities.XamlIntegration;
using System.Text.Json;
using System.Xaml;
using Super.Extensions;
using UiPath.Core.Activities;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

public sealed class SecurityActivityTests
{
    private readonly Memory _memory = new();
    private readonly List<bool> _results = [];

    internal static Activity Send(string? name, ICollection<bool> accepted, Dictionary<string, object>? properties = null)
    {
        var result = new Variable<bool>();
        return new Sequence
        {
            Variables = { result },
            Activities =
            {
                new SendSecurityEvent
                {
                    EventName = new InArgument<string>(_ => name!),
                    EventProperties = properties?.ToDictionary(row => row.Key, row => (InArgument)new InArgument<object>(_ => row.Value)),
                    Accepted = result
                },
                new AddToCollection<bool> { Collection = new InArgument<ICollection<bool>>(_ => accepted), Item = result }
            }
        };
    }

    internal static Activity Test(ICollection<bool> delivered)
    {
        var result = new Variable<bool>();
        return new Sequence
        {
            Variables = { result },
            Activities =
            {
                new TestSecuritySink { Delivered = result },
                new AddToCollection<bool> { Collection = new InArgument<ICollection<bool>>(_ => delivered), Item = result }
            }
        };
    }

    internal static Sequence Job(params Activity[] steps)
    {
        var root = new Sequence { Activities = { new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle } } };
        foreach (var step in steps) root.Activities.Add(step);
        return root;
    }

    private SecurityEventForwarder Allowing(params string[] properties) => new(new SecuritySettings
    {
        Enabled = true, Destinations = [new(_memory.Open)], Properties = properties.ToHashSet()
    });

    private JsonElement Business => Assert.Single(_memory.Records, record => record.Kind() == "business");

    [Fact]
    public void BothActivitiesReachTheConfiguredFile()
    {
        using var job = new RobotJob();
        RobotJob.Set("PROPERTIES", "Region");
        JsonElement[]? during = null;
        Assert.Null(job.Run(Job(Send("AccessApproved", _results, new() { ["Region"] = "West", ["Reviewer"] = "private-name" }),
            Test(_results), new Probe(() => during = job.Records))));

        Assert.Equal([true, true], _results);
        // The test waits for the write, so an operator can look at the file right after it.
        Assert.Contains(during!, record => record.Kind() == "test");
        var records = job.Records;
        Assert.Equal(["run.started Started", "business Reported", "test Reported", "run.completed Closed"],
            records.Select(record => record.Kind() + " " + record.Outcome()));
        Assert.Equal("AccessApproved", records[1].Text(Security + "label"));
        Assert.Equal("West", records[1].Text(PropertyPrefix + "Region"));
        Assert.All(records, record => Assert.Equal(job.Id.ToString("D"), record.Text(JobKey)));
        Assert.DoesNotContain(records, record => record.GetRawText().Contains("private-name"));
        Assert.Single(job.Output.GetFiles());
    }

    [Fact]
    public void AnUnwritableDestinationFailsTheTestButNotTheJob()
    {
        using var job = new RobotJob();
        // A regular file in place of the directory also fails for elevated test runners.
        File.WriteAllText(job.Output.FullName, "existing");
        Assert.Null(job.Run(Job(Send("AccessApproved", _results), Test(_results), new GetRobotCredential())));

        Assert.Equal([true, false], _results);
        Assert.Contains(job.Messages, message => message.Contains("SUPER-D009"));
        Assert.DoesNotContain(job.Messages, message => message.Contains(job.Output.FullName));
        Assert.Equal("existing", File.ReadAllText(job.Output.FullName));
    }

    [Fact]
    public void NeitherActivityClaimsSuccessWithoutAnEnabledForwarder()
    {
        Assert.False(Assert.IsType<bool>(WorkflowInvoker.Invoke(new SendSecurityEvent { EventName = "AccessApproved" })["Accepted"]));
        Assert.False(Assert.IsType<bool>(WorkflowInvoker.Invoke(new TestSecuritySink())["Delivered"]));

        Assert.Null(Run(Job(Send("AccessApproved", _results), Test(_results)), [new SecurityEventForwarder(SecuritySettings.Off)]));
        Assert.Equal([false, false], _results);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("approved.by.jane@example.invalid")]
    public void AnUnusableNameSendsNothingAndKeepsTheJobRunning(string? name)
    {
        Assert.Null(Run(Job(Send(name, _results), Send("PasswordReset", _results)), [Allowing()]));
        Assert.Equal([false, true], _results);
        Assert.Equal("PasswordReset", Business.Text(Security + "label"));
    }

    // An asset can hold the list. The text of an ordinary setting is no secret, so an event can contain it.
    [Fact]
    public void AnAssetWithTheAllowedNamesHidesNoEvent()
    {
        using var job = new RobotJob();
        job.Assets["Names"] = "Order";
        job.ProjectSettings[SiemSettingKeys.Properties] = "asset:Names";
        Assert.Null(job.Run(Job(Send("OrderApproved", _results, new() { ["Order"] = 5 }))));
        Assert.Equal([true], _results);
        var record = Assert.Single(job.Records, record => record.Kind() == "business");
        Assert.Equal(("OrderApproved", "5"), (record.Text(Security + "label"), record.Text(PropertyPrefix + "Order")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortAssetValueHidesNoField(bool captureInputs)
    {
        using var job = new RobotJob();
        job.Assets["Limit"] = "1";
        job.ProjectSettings[SuperExtensionsSettingKeys.FailureThreshold] = "asset:Limit";
        if (captureInputs) RobotJob.Set("CAPTURE_INPUTS", "true");
        Assert.Null(job.Run(Job(new GetRobotCredential { DisplayName = "Read login 1", AssetName = "Portal 1" })));

        var records = job.Records;
        Assert.Equal(["run.started", "credential.read", "run.completed"], records.Select(record => record.Kind()));
        Assert.All(records, record => Assert.Equal("1.2.3", record.Text(ServiceVersion)));
        Assert.Equal(("Read login 1", captureInputs ? "Portal 1" : null), (records[1].Step(), records[1].Input("AssetName")));
    }

    // Failure snapshots hide every text that repeats a setting from an asset, in all extensions of the run.
    [Fact]
    public void AShortAssetValueHidesNoEventWhileFailureSnapshotsAreOn()
    {
        var root = new Sequence { Activities = { new GetRobotCredential(), Send("RobotRetired", _results, new() { ["Region"] = "Robot hall" }) } };
        var settings = new RobotJob.Reader(new() { [SuperExtensionsSettingKeys.SensitiveNames] = "asset:Names" }, new() { ["Names"] = "Robot" });
        new WorkflowInvoker(root).UseSuperExtensions(root, [new Snapshots(), Allowing("Region")], projectSettings: settings).Invoke(Limit);
        Assert.Equal([true], _results);
        Assert.Equal(("RobotRetired", "Robot hall"), (Business.Text(Security + "label"), Business.Text(PropertyPrefix + "Region")));
        // The dispatcher has already hidden the step's name from every extension. The type still identifies the step.
        Assert.Equal(("Configuration details withheld.", typeof(GetRobotCredential).FullName),
            (_memory.Actions[0].Step(), _memory.Actions[0].Text(ActivityClrType)));
    }

    [Theory]
    [InlineData("mask")]
    [InlineData("drop")]
    public void ANameThatTheRedactionPolicyMatchesSendsNothingAndSaysWhy(string mode)
    {
        using var job = new RobotJob();
        job.ProjectSettings[SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"mode":"{{mode}}","patterns":["Jane"]}""";
        Assert.Null(job.Run(Job(Send("ApprovedByJane", _results), Send("two words", _results), Send("Approved", _results))));
        Assert.Equal([false, false, true], _results);
        Assert.Equal("Approved", Assert.Single(job.Records, record => record.Kind() == "business").Text(Security + "label"));
        var reasons = job.Messages.Where(message => message.Contains("SUPER-D014")).ToArray();
        Assert.Equal(2, reasons.Length);
        Assert.Contains("The name of a security event repeats a credential or matches the redaction policy.", reasons[0]);
        Assert.Contains("needs a short fixed event name", reasons[1]);
        Assert.DoesNotContain(job.Messages, message => message.Contains("Jane"));
    }

    [Fact]
    public void ClearingTheOptionalFieldsDoesNotPreventTheEvent()
    {
        Assert.Null(Run(Job(new SendSecurityEvent { EventName = "AccessApproved", EventProperties = null, Accepted = null }),
            [Allowing("Region")]));
        Assert.Equal("AccessApproved", Business.Text(Security + "label"));
    }

    // Studio stores a row as a typed argument with a key, as it does for Track Event.
    [Fact]
    public void RowsKeepTheirTypeWhenAWorkflowIsSavedAndOpened()
    {
        string xaml = """
            <siem:SendSecurityEvent EventName="OrderExported"
                xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities">
              <siem:SendSecurityEvent.EventProperties>
                <InArgument x:TypeArguments="x:Int32" x:Key="ItemCount">42</InArgument>
              </siem:SendSecurityEvent.EventProperties>
            </siem:SendSecurityEvent>
            """;
        SendSecurityEvent Open() => Assert.IsType<SendSecurityEvent>(ActivityXamlServices.Load(new StringReader(xaml)));
        xaml = XamlServices.Save(Open());
        var activity = Open();
        Assert.IsType<InArgument<int>>(Assert.Single(activity.EventProperties, row => row.Key == "ItemCount").Value);
        Assert.Null(Run(Job(activity), [Allowing("ItemCount")]));
        Assert.Equal("42", Business.Text(PropertyPrefix + "ItemCount"));
    }

    [Fact]
    public void ARowWithoutAValueFailsValidationWithoutEchoingItsKey()
    {
        var activity = new SendSecurityEvent { EventName = "AccessApproved", EventProperties = { ["private-key"] = null! } };
        var error = Assert.Throws<InvalidWorkflowException>(() => WorkflowInvoker.Invoke(activity));
        Assert.Contains("value expression", error.Message);
        Assert.DoesNotContain("private-key", error.Message);
    }

    [Fact]
    public void OnlyAllowedSimpleValuesAreRecorded()
    {
        var time = new DateTimeOffset(2026, 3, 19, 10, 15, 30, TimeSpan.Zero);
        Assert.Null(Run(Job(Send("OrderExported", _results, new()
        {
            ["Region"] = "West", ["Count"] = 3, ["Approved"] = true, ["When"] = time, ["Empty"] = null!,
            ["Password"] = "withheld-canary", ["Details"] = new Explosive(), ["Rows"] = new[] { "withheld-canary" },
            ["Long"] = new string('a', 257), ["Reviewer"] = "withheld-canary", ["bad name"] = "withheld-canary"
        })), [Allowing("Region", "Count", "Approved", "When", "Empty", "Password", "Details", "Rows", "Long")]));

        Assert.Equal([true], _results);
        var values = Business.EnumerateObject().Where(field => field.Name.StartsWith(PropertyPrefix))
            .ToDictionary(field => field.Name[PropertyPrefix.Length..], field => field.Value.GetString());
        Assert.Equal(["Approved", "Count", "Region", "When"], values.Keys.Order());
        Assert.Equal(("West", "3"), (values["Region"], values["Count"]));
        Assert.Equal(time, DateTimeOffset.Parse(values["When"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain("withheld-canary", _memory.Text);
    }

    [Fact]
    public void AValueNamedByAnotherEntryIsWithheld()
    {
        // Key is not on the allow-list, yet it says what Value holds.
        Assert.Null(Run(Job(Send("SettingChanged", _results, new() { ["Key"] = "Password", ["Value"] = "withheld-canary" })),
            [Allowing("Value")]));
        Assert.Equal([true], _results);
        Assert.DoesNotContain(PropertyPrefix, Business.GetRawText());
    }

    [Fact]
    public void RegisteredSinksReceiveTheSameRecordsWithoutLatencySampling()
    {
        var sink = new Receiver();
        var forwarder = new SecurityEventForwarder(new SecuritySettings { Enabled = true, RegisteredSinks = true });
        Assert.Null(Run(Job(new GetRobotCredential(), Send("AccessApproved", _results), Test(_results)), [forwarder, sink],
            new() { [SuperExtensionsSettingKeys.VolumePolicy] = """{"slowest":0,"slowRunMs":0,"successPercent":0}""" }));

        Assert.Equal([true, true], _results);
        Assert.Equal(["run.started", "credential.read", "business", "test", "run.completed"], sink.Records.Select(record => record.Kind()));
        Assert.All(sink.Events, item =>
        {
            Assert.Equal(SecurityRecord.Name, item.Name);
            Assert.Equal(Produced(item.Properties["Record"]).Text(WorkflowInstanceId), item.Properties[WorkflowInstanceId]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrFailingSinksReportFalse(bool failing)
    {
        var forwarder = new SecurityEventForwarder(new SecuritySettings { Enabled = true, RegisteredSinks = true });
        IActivityExtension[] extensions = failing ? [forwarder, new Broken()] : [forwarder];
        Assert.Null(Run(Job(Send("AccessApproved", _results), Test(_results)), extensions));
        Assert.Equal([false, false], _results);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATestNeedsEveryRegisteredSinkButAnEventNeedsOnlyOne(bool declines)
    {
        var sink = new Receiver();
        var forwarder = new SecurityEventForwarder(new SecuritySettings { Enabled = true, RegisteredSinks = true });
        Assert.Null(Run(Job(Send("AccessApproved", _results), Test(_results)),
            [forwarder, declines ? new Declining() : new Broken(), sink]));
        Assert.Equal([true, false], _results);
        Assert.Equal(["business", "test"], sink.Records.Select(record => record.Kind()).Where(kind => !kind.StartsWith("run.")));
    }

    [Fact]
    public void ATestNeedsEveryDestinationToConfirmTheWrite()
    {
        var forwarder = new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true,
            Destinations = [new(_memory.Open), new(() => new SinkPipeline(new Refusing(), new SinkOptions { MaxRetries = 0 }))]
        });
        Assert.Null(Run(Job(Send("AccessApproved", _results), Test(_results)), [forwarder]));
        Assert.Equal([true, false], _results);
        Assert.Contains(_memory.Records, record => record.Kind() == "test");
    }

    // The destination takes the event without an error, but that proves nothing.
    [Fact]
    public void ATestFailsForADestinationThatCanLoseWhatItAccepts()
    {
        var forwarder = new SecurityEventForwarder(new SecuritySettings { Enabled = true, Destinations = [new(_memory.Open, Confirms: false)] });
        Assert.Null(Run(Job(Send("AccessApproved", _results), Test(_results)), [forwarder]));
        Assert.Equal([true, false], _results);
        Assert.Contains(_memory.Records, record => record.Kind() == "test");
    }

    private sealed class Probe(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }

    private sealed class Explosive
    {
        public string Secret => throw new InvalidOperationException("getter");
        public override string ToString() => throw new InvalidOperationException("text");
    }

    private sealed class Refusing : ISink
    {
        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) =>
            throw new IOException("refused");
    }

    private sealed class Receiver : IActivityExtension, IRunRecordSink
    {
        internal List<SinkEvent> Events { get; } = [];
        internal IEnumerable<JsonElement> Records => Events.Select(item => Produced(item.Properties["Record"]));
        public string Name => "Security test receiver";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => Events.Add(record);
    }

    private sealed class Snapshots : IActivityExtension, IFaultEvidenceConsumer
    {
        public string Name => "Failure snapshots";
        public bool AppliesTo(Activity activity) => false;
        FaultDetailOptions? IFaultEvidenceConsumer.FaultDetails => new(Messages: true, Stack: false);
    }

    // A sink that is installed but has no connection settings answers like this.
    private sealed class Declining : IActivityExtension, IRunRecordSink
    {
        public string Name => "Declining receiver";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) { }
        public bool TryEnqueueRecord(SinkEvent record) => false;
    }

    private sealed class Broken : IActivityExtension, IRunRecordSink
    {
        public string Name => "Failing receiver";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => throw new InvalidOperationException("receiver failure");
    }
}
