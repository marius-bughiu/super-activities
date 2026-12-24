using System.Activities;
using System.Activities.Statements;
using System.Security;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Extensions;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityActivityTests;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>Whole jobs with the settings of an operator and a model of the HTTP Event Collector.</summary>
public sealed class SplunkTests : IDisposable
{
    private readonly HecServer _server = new();
    private readonly RobotJob _job = new();
    private readonly List<bool> _results = [];
    private readonly Variable<SuperStatus> _status = new();
    private SuperStatus? _last;

    public SplunkTests()
    {
        RobotJob.Set("SPLUNK_URL", _server.Address);
        RobotJob.Set("SPLUNK_TOKEN", HecServer.Token);
    }

    public void Dispose()
    {
        _server.Dispose();
        _job.Dispose();
        string all = string.Join('\n', _job.Messages) + JsonSerializer.Serialize(_last);
        Assert.DoesNotContain(HecServer.Token, all);
        Assert.DoesNotContain(HecServer.AckToken, all);
    }

    private Exception? Run(params Activity[] steps)
    {
        var root = Job(steps);
        root.Variables.Add(_status);
        root.Activities.Add(new GetSuperStatus { Status = _status });
        root.Activities.Add(new Probe<SuperStatus>(_status, value => _last = value));
        return _job.Run(root);
    }

    private Activity SendToSplunk(string? name = "AccessApproved", string? index = null, string? sourceType = null, Dictionary<string, object>? properties = null)
    {
        var result = new Variable<bool>();
        return new Sequence
        {
            Variables = { result },
            Activities =
            {
                new SendSplunkEvent
                {
                    EventName = new InArgument<string>(_ => name!), Index = new InArgument<string>(_ => index!), SourceType = new InArgument<string>(_ => sourceType!),
                    EventProperties = properties?.ToDictionary(row => row.Key, row => (InArgument)new InArgument<object>(_ => row.Value)), Accepted = result
                },
                new AddToCollection<bool> { Collection = new InArgument<ICollection<bool>>(_ => _results), Item = result }
            }
        };
    }

    private string[] Warnings(string code) => [.. _job.Messages.Where(message => message.Contains(code))];

    [Fact]
    public void AJobDeliversTheSameRecordsToSplunkAndToTheFile()
    {
        RobotJob.Set("SPLUNK_INDEX", "security");
        RobotJob.Set("SPLUNK_HOST", "robot-host");
        Assert.Null(Run(Send("AccessApproved", _results), Test(_results)));

        Assert.Equal([true, true], _results);
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), _server.Indexed.Select(item => item.Id));
        Assert.All(_server.Indexed, item =>
        {
            var record = Produced(item.Json["event"]!.ToJsonString());
            Assert.Equal(("security", "super:security", "M.Super.Siem.Activities", "robot-host"), (item.Index, item.Text("sourcetype"), item.Text("source"), item.Text("host")));
            // The time of the event, not the time of the delivery.
            Assert.Equal(DateTime.Parse(record.Text(Security + "time")!, null, System.Globalization.DateTimeStyles.AdjustToUniversal).Ticks / TimeSpan.TicksPerMillisecond,
                DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerMillisecond + (long)(1000 * decimal.Parse(item.Json["time"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)));
        });
        Assert.Empty(Warnings("SUPER-D009"));
        Assert.Empty(Warnings("SUPER-D014"));
    }

    // The variables of docs/splunk.md, with the address of the model.
    [Fact]
    public void AnAiAuditRecordArrivesLikeAnyOther()
    {
        Assert.Null(Run(new WriteAiAuditRecord { Outcome = AiCallOutcome.Completed, Provider = "example", Model = "model-a", RequireRecord = true }));

        var item = Assert.Single(_server.Indexed, item => item.Field("event_name") == "ai.call");
        Assert.Equal(("completed", "model-a"), ((string?)item.Json["event"]![SecurityRecord.Ai + "outcome"], (string?)item.Json["event"]!["gen_ai.request.model"]));
        // The model runs on another system.
        Assert.NotNull(item.Field("src"));
        Assert.Null(item.Field("dest"));
    }

    [Fact]
    public void TheVariablesOfTheGuideWork()
    {
        string guide = File.ReadAllText(Path.Combine(Root, "splunk.md"));
        var variables = System.Text.RegularExpressions.Regex.Matches(guide, @"SUPER_SIEM_(\w+)=([^\s`]+)")
            .DistinctBy(match => match.Value).ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
        Assert.Equal(["FLUSH_TIMEOUT_SECONDS", "SPLUNK_ACKNOWLEDGE", "SPLUNK_COMPRESS", "SPLUNK_INDEX", "SPLUNK_TOKEN", "SPLUNK_URL"], variables.Keys.Order());
        foreach (var (name, value) in variables) RobotJob.Set(name, value);
        RobotJob.Set("SPLUNK_URL", _server.Address);
        // The model has two indexes. Splunk itself decides about a real one.
        RobotJob.Set("SPLUNK_INDEX", "security");
        _job.Assets[variables["SPLUNK_TOKEN"]["asset:".Length..]] = HecServer.AckToken;
        Assert.Null(Run(Test(_results)));
        Assert.Equal([true], _results);
        Assert.True(SplunkSettings.ValidIndex(variables["SPLUNK_INDEX"]));
        Assert.All(_server.Requests, request => Assert.Equal("gzip", request.Headers["Content-Encoding"]));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/services/collector")]
    [InlineData("/services/collector/event")]
    public void TheAddressCanIncludeTheEndpoint(string path)
    {
        RobotJob.Set("SPLUNK_URL", _server.Address + path);
        Assert.Null(Run());
        Assert.NotEmpty(_server.Indexed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOperatorCanNameAnAssetForTheToken(bool credentials)
    {
        RobotJob.Set("SPLUNK_TOKEN", "asset:SplunkToken");
        var token = new SecureString();
        foreach (char c in HecServer.Token) token.AppendChar(c);
        var root = Job();
        var values = new Dictionary<string, SecureString> { ["SplunkToken"] = token };
        if (credentials) ((SuperInitialize)root.Activities[0]).Credentials = new InArgument<Dictionary<string, SecureString>>(_ => values);
        else _job.Assets["SplunkToken"] = HecServer.Token;
        Assert.Null(_job.Run(root));
        Assert.NotEmpty(_server.Indexed);
    }

    // A project cannot choose where the events go or bring the token.
    [Fact]
    public void AProjectCanNeitherAddSplunkNorSupplyTheToken()
    {
        RobotJob.Set("SPLUNK_TOKEN", null);
        _job.ProjectSettings["Super.Siem.Splunk.Token"] = HecServer.Token;
        Assert.Null(Run());
        Assert.Contains("Token is missing", Assert.Single(Warnings("SUPER-D014")));

        RobotJob.Set("SPLUNK_URL", null);
        _job.ProjectSettings["Super.Siem.Splunk.Url"] = _server.Address;
        _job.Messages.Clear();
        Assert.Null(Run());
        Assert.Empty(Warnings("SUPER-D014"));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("URL", "not an address")]
    [InlineData("URL", "http://splunk.example.org:8088")]
    [InlineData("URL", "https://user:secret-value@splunk.example.org")]
    [InlineData("URL", "https://splunk.example.org/?token=secret-value")]
    [InlineData("TOKEN", "secret-value\n")]
    [InlineData("TOKEN", "asset:Missing")]
    [InlineData("TOKEN", null)]
    [InlineData("INDEX", "_internal")]
    [InlineData("INDEX", "My Index")]
    [InlineData("SOURCETYPE", "a\"b")]
    [InlineData("COMPRESS", "secret-value")]
    [InlineData("ACKNOWLEDGE", "1")]
    public void AMistakeInTheSplunkSettingsCostsOnlySplunk(string name, string? value)
    {
        RobotJob.Set("SPLUNK_" + (name == "SOURCETYPE" ? "SOURCE_TYPE" : name), value);
        Assert.Null(Run(Test(_results), SendToSplunk()));
        // The test reports the missing destination, and the file still has every record.
        Assert.Equal([false, false], _results);
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Contains("Splunk gets no security events", Warnings("SUPER-D014")[0]);
        Assert.DoesNotContain(_job.Messages, message => message.Contains("secret-value"));
        Assert.Empty(_server.Requests);
    }

    // These settings are for all sinks of the run, but the files need none of them.
    [Theory]
    [InlineData("asset:Missing")]
    [InlineData("""{"proxyMode":"explicit","proxyUrl":"http://proxy.example.org:8080","proxyUsername":"robot"}""")]
    [InlineData("secret-value")]
    public void BrokenHttpSettingsCostOnlySplunk(string settings)
    {
        _job.ProjectSettings[SuperExtensionsSettingKeys.OutboundHttp] = settings;
        _job.ProjectSettings[SuperExtensionsSettingKeys.ProxyPassword] = "asset:Missing";
        Assert.Null(Run(Test(_results)));
        Assert.Equal([false], _results);
        Assert.Equal(["run.started", "test", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.EndsWith("Check the outbound HTTP settings. Other destinations are not affected. [SUPER-D014]", Warnings("SUPER-D014")[0]);
        Assert.Empty(Warnings("SUPER-D004"));
        Assert.DoesNotContain(_job.Messages, message => message.Contains("secret-value"));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("token")]
    [InlineData("disabled")]
    [InlineData("closed")]
    public void ARefusalOrAMissingServerIsOneMessageAndNeverFailsTheJob(string fault)
    {
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "3");
        if (fault == "token") RobotJob.Set("SPLUNK_TOKEN", "bad-token-of-the-operator");
        else if (fault == "disabled") _server.TokenDisabled = true;
        else _server.Stop();
        Assert.Null(Run(Send("AccessApproved", _results), Test(_results)));

        Assert.Equal([true, false], _results);
        // The other two lines with a code are the result of the test and the counters in the summary of the run.
        Assert.Contains(fault == "closed" ? "could not be reached" : "refused the token",
            Assert.Single(_job.Messages, message => message.StartsWith("[SuperExtensions] Splunk ")));
        Assert.DoesNotContain(_job.Messages, message => message.Contains("bad-token"));
        Assert.Contains("run.completed", _job.Records.Select(record => record.Kind()));
        Assert.Contains(_last!.Sinks, sink => sink.Name == SplunkSink.Name);
    }

    // The limit covers all destinations together.
    [Fact]
    public void AServerThatNeverAnswersDelaysTheEndByOneSharedLimit()
    {
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "1");
        for (int i = 0; i < 50; i++) _server.Faults.Enqueue(HecServer.Answer(503, headers: "Retry-After: 120\r\n"));
        long start = Environment.TickCount64;
        Assert.Null(Run());
        Assert.InRange(Environment.TickCount64 - start, 900, 10_000);
        Assert.Equal(["run.started", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Contains(_job.Messages, message => message.Contains("run summary") && message.Contains("SecuritySplunk(accepted=2 exported=0"));
    }

    [Fact]
    public void AnAcknowledgedJobDeliversEveryRecordOnce()
    {
        RobotJob.Set("SPLUNK_TOKEN", HecServer.AckToken);
        RobotJob.Set("SPLUNK_ACKNOWLEDGE", "true");
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "30");
        Assert.Null(Run(Test(_results)));
        Assert.Equal([true], _results);
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), _server.Indexed.Select(item => item.Id));
    }

    // Behind a load balancer, another indexer can answer the questions. Splunk still gets the whole job.
    [Fact]
    public void AJobWithoutAnyAcknowledgementStillSendsEveryRecord()
    {
        _server.AcksForgotten = true;
        RobotJob.Set("SPLUNK_TOKEN", HecServer.AckToken);
        RobotJob.Set("SPLUNK_ACKNOWLEDGE", "true");
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "2");
        // This warning comes only when the time is over. The job still waits for it.
        _job.Logging = message => Thread.Sleep(message.Contains("did not confirm in time") ? 200 : 0);
        Assert.Null(Run(Test(_results), Send("AccessApproved", _results)));
        // The test waited for a confirmation. The other event only had to enter the queue.
        Assert.Equal([false, true], _results);
        Assert.Equal(4, _job.Records.Count());
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), _server.Indexed.Select(item => item.Id));
        Assert.Contains(_job.Messages, message => message.StartsWith("[SuperExtensions] Splunk accepted security events but did not confirm"));
    }

    // Splunk never confirms the start of the run. That says nothing about the test event.
    [Fact]
    public void TheTestWaitsOnlyForItsOwnEvent()
    {
        _server.AcksForgotten = true;
        _server.OnAccepted = () => _server.AcksForgotten = false;
        RobotJob.Set("SPLUNK_TOKEN", HecServer.AckToken);
        RobotJob.Set("SPLUNK_ACKNOWLEDGE", "true");
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "3");
        long start = 0, end = 0;
        Assert.Null(Run(new Probe<SuperStatus>(_status, _ =>
        {
            Assert.True(SpinWait.SpinUntil(() => _server.Posts.Length == 1, Limit));
            start = Environment.TickCount64;
        }), Test(_results), new Probe<SuperStatus>(_status, _ => end = Environment.TickCount64)));
        Assert.Equal([true], _results);
        Assert.InRange(end - start, 0, 2_900);
        Assert.DoesNotContain(_job.Messages, message => message.Contains("SUPER-D009") && message.Contains("test event"));
    }

    // Both events enter the queue at the same time. Splunk never confirms the one for the other index.
    [Fact]
    public void AnEventNextToItDoesNotDelayTheTest()
    {
        _server.SilentIndex = "security";
        RobotJob.Set("SPLUNK_TOKEN", HecServer.AckToken);
        RobotJob.Set("SPLUNK_ACKNOWLEDGE", "true");
        RobotJob.Set("FLUSH_TIMEOUT_SECONDS", "3");
        Assert.Null(Run(SendToSplunk(index: "security"), Test(_results)));
        Assert.Equal([true, true], _results);
        Assert.Equal(["main", "main", "main", "security"], _server.Indexed.Select(item => item.Index).Order());
    }

    [Fact]
    public void AnotherEventThatSplunkRefusesDoesNotFailTheTest()
    {
        Assert.Null(Run(SendToSplunk(index: "unknown"), Test(_results)));
        Assert.Equal([true, true], _results);
        Assert.Contains("refused an index", Assert.Single(_job.Messages, message => message.StartsWith("[SuperExtensions] Splunk ")));
    }

    // A workflow can name an index that the token does not allow. The operator's records must not suffer.
    [Fact]
    public void AWrongIndexInTheWorkflowCostsNoOtherRecord()
    {
        Assert.Null(Run(SendToSplunk(index: "unknown"), Send("AccessApproved", _results)));
        Assert.Equal(["run.started", "business", "run.completed"], _job.Records.Select(record => record.Kind()));
        Assert.Equal(_job.Records.Select(record => record.Text(Security + "id")), _server.Indexed.Select(item => item.Id));
    }

    [Fact]
    public void SendSplunkEventReachesOnlySplunkWithItsOwnIndexAndSourceType()
    {
        RobotJob.Set("PROPERTIES", "Region");
        Assert.Null(Run(SendToSplunk(index: "security", sourceType: "contoso:access",
            properties: new() { ["Region"] = "West", ["Reviewer"] = "private-name" }), SendToSplunk("Defaults", index: " ")));

        Assert.Equal([true, true], _results);
        Assert.Equal(["run.started", "run.completed"], _job.Records.Select(record => record.Kind()));
        // The events for the index of the operator go first.
        var sent = _server.Indexed.Where(item => item.Field("event_name") == "business").OrderByDescending(item => item.Index).ToArray();
        Assert.Equal([("security", "contoso:access"), ("main", "super:security")], sent.Select(item => (item.Index, item.Text("sourcetype")!)));
        var record = Produced(sent[0].Json["event"]!.ToJsonString());
        Assert.Equal(("AccessApproved", "West"), (record.Text(Security + "label"), record.Text(TelemetryConventions.PropertyPrefix + "Region")));
        Assert.DoesNotContain(_server.Requests, request => System.Text.Encoding.UTF8.GetString(request.Body).Contains("private-name"));
    }

    [Theory]
    [InlineData("not a label", null, null, "short fixed event name")]
    [InlineData("AccessApproved", "_audit", null, "valid index and source type")]
    [InlineData("AccessApproved", null, "white space", "valid index and source type")]
    [InlineData("AccessApproved", HecServer.Token, null, "The index for Send Splunk Event repeats a credential")]
    [InlineData("AccessApproved", null, HecServer.Token, "The source type for Send Splunk Event repeats a credential")]
    public void SendSplunkEventRefusesNamesThatAreNotFixedAndSafe(string name, string? index, string? sourceType, string reason)
    {
        Assert.Null(Run(SendToSplunk(name, index, sourceType)));
        Assert.Equal([false], _results);
        Assert.Contains(reason, Assert.Single(Warnings("SUPER-D014")));
        Assert.DoesNotContain(_server.Indexed, item => item.Field("event_name") == "business");
    }

    [Fact]
    public void SendSplunkEventWithoutSplunkOrWithTheForwarderOffDoesNothing()
    {
        RobotJob.Set("SPLUNK_URL", null);
        Assert.Null(Run(SendToSplunk()));
        Assert.Contains("needs a working Splunk destination", Assert.Single(Warnings("SUPER-D014")));
        RobotJob.Set("SPLUNK_URL", _server.Address);
        RobotJob.Set("ENABLED", "false");
        Assert.Null(Run(SendToSplunk()));
        Assert.Equal([false, false], _results);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckSuperConnectionsNamesTheSplunkAddressWithoutTheToken(bool closed)
    {
        if (closed) _server.Stop();
        SuperStatus? found = null;
        Assert.Null(Run(new CheckSuperConnections { Status = _status }, new Probe<SuperStatus>(_status, value => found = value)));
        var sink = Assert.Single(found!.Sinks, sink => sink.Name == SplunkSink.Name);
        Assert.Equal(!closed, sink.Connectivity!.Reachable);
        if (closed) return;
        var probe = Assert.Single(_server.Requests, request => request.Method != "POST");
        Assert.False(probe.Headers.ContainsKey("Authorization"));
    }

    private sealed class Probe<T> : CodeActivity, ISuppressArgumentCapture
    {
        private readonly Action<T> _read;
        public InArgument<T> Value { get; set; }

        internal Probe(Variable<T> value, Action<T> read)
        {
            _read = read;
            Value = new InArgument<T>(value);
        }

        protected override void Execute(CodeActivityContext context) => _read(Value.Get(context));
    }
}
