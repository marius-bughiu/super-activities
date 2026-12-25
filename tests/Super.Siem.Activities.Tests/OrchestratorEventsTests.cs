using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Extensions.Core.Tests;
using Xunit;
using static Super.Extensions.SecurityRecord;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>What the three activities make of audit entries and jobs, against a model of Orchestrator over HTTPS.</summary>
public sealed class OrchestratorEventsTests : IAsyncLifetime
{
    private readonly OrchestratorServer _server = new();
    private readonly HecServer _splunk = new();
    private readonly List<(int Count, bool Completed)> _results = [];
    private OrchestratorModel Model => _server.Model;
    private DateTimeOffset End => Model.Now.AddMinutes(-1);
    private JsonElement[] Sent => [.. _server.Job.Records.Where(record => record.Text(OrchestratorPrefix + "source") != null)];
    // Without the check of each record, which takes long for thousands of them.
    private string Files => _server.Job.Output.Exists ? string.Join("", _server.Job.Output.GetFiles("*.jsonl").Select(SecurityTestData.Read)) : "";
    private string Checkpoint => (string)Model.Assets.Single()["StringValue"]!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        string log = string.Join('\n', _server.Job.Messages);
        Assert.DoesNotContain(OrchestratorServer.Secret, log);
        Assert.DoesNotContain("marker", log + Files);
        Environment.SetEnvironmentVariable(RunConfiguration.DisableKey, null);
        _splunk.Dispose();
        await _server.DisposeAsync();
    }

    private ForwardOrchestratorEvents Forward(OrchestratorEventSource source = OrchestratorEventSource.TenantAudit, string? url = null) => new()
    {
        Source = source, CheckpointAsset = "SuperAuditForwarder", CheckpointFolder = "71", FolderPath = source == OrchestratorEventSource.Jobs ? "Finance" : null!,
        Scope = url == null ? "OR.Audit.Read OR.Jobs.Read OR.Assets" : null!, OrchestratorUrl = url!
    };

    private Exception? Run(params ForwardOrchestratorEvents[] steps) => Run(null, steps);

    private Exception? Run(SecurityEventForwarder? forwarder, params ForwardOrchestratorEvents[] steps)
    {
        var (count, completed) = (new Variable<int>(), new Variable<bool>());
        var root = SecurityActivityTests.Job([.. steps.SelectMany(step =>
        {
            (step.ForwardedCount, step.Completed) = (count, completed);
            return new Activity[] { step, new Keep(this) { Count = count, Completed = completed } };
        })]);
        root.Variables.Add(count);
        root.Variables.Add(completed);
        return forwarder == null ? _server.Job.Run(root) : _server.Job.Run(root, forwarder);
    }

    private sealed class Keep(OrchestratorEventsTests test) : CodeActivity
    {
        public InArgument<int> Count { get; set; } = new();
        public InArgument<bool> Completed { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => test._results.Add((Count.Get(context), Completed.Get(context)));
    }

    /// <summary>Run one of the reading activities and return its records and where it ended.</summary>
    private (JsonElement[] Records, DateTimeOffset Until) Read(ReadEventsActivity step)
    {
        var (records, until) = (new Variable<string[]>(), new Variable<DateTimeOffset>());
        (step.Records, step.ReadUntil) = (records, until);
        (string[]? Records, DateTimeOffset Until) result = default;
        var error = _server.Job.Run(new Sequence
        {
            Variables = { records, until },
            Activities = { step, new Take(value => result = value) { Records = records, Until = until } }
        });
        if (error != null) throw error;
        return ([.. result.Records!.Select(Produced)], result.Until);
    }

    private sealed class Take(Action<(string[], DateTimeOffset)> take) : CodeActivity
    {
        public InArgument<string[]> Records { get; set; } = new();
        public InArgument<DateTimeOffset> Until { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => take((Records.Get(context), Until.Get(context)));
    }

    private bool Warned(string code) => _server.Job.Messages.Any(message => message.Contains(code));

    private void UseSplunk()
    {
        RobotJob.Set("SPLUNK_URL", _splunk.Address);
        RobotJob.Set("SPLUNK_TOKEN", HecServer.Token);
    }

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);

    private void Publish(string name, string items, List<JsonObject> list) =>
        list.AddRange(OrchestratorServer.Published(name, items).Select(item => item!.DeepClone().AsObject()));

    [Theory]
    [InlineData("cloud", true)]
    [InlineData("cloud", false)]
    [InlineData("standalone", false)]
    public void ThePublishedJobsBecomeTheirEvents(string deployment, bool robot)
    {
        Publish("jobs", "value", Model.Jobs);
        _server.Robot.Provider.Resource = () => Task.FromResult(_server.Address(deployment));
        var step = new ReadJobEvents
        {
            FolderPath = "71", From = new(_ => At("2018-01-15T00:00:00Z")), To = new(_ => At("2018-03-05T18:27:38Z")),
            Scope = robot ? "OR.Jobs.Read" : null!, OrchestratorUrl = robot ? null! : _server.Address(deployment)
        };
        var (records, until) = Read(step);

        Assert.Equal(At("2018-03-05T18:27:38Z"), until);
        // The last job ended half a second after the window.
        Assert.Equal(["job.created", "job.started", "job.completed", "job.created", "job.started", "job.stopped", "job.created", "job.started"], records.Select(record => record.Kind()));
        Assert.Equal(["Reported", "Started", "Closed", "Reported", "Started", "Canceled", "Reported", "Started"], records.Select(record => record.Outcome()));
        var ended = records[2];
        Assert.Equal(("2018-01-15T18:18:47.5870000Z", "1c7222dc-416f-4c60-9b17-88262c91768f", "Sample_Process", "SAMPLE-HOST", "Shared"),
            (ended.Text(Security + "time"), ended.Text(JobKey), ended.Text(ServiceName), ended.Text(HostName), ended.Text(FolderName)));
        Assert.Equal(("jobs", "125161", "Successful", "Manual", _server.Address(deployment).TrimEnd('/') + "/"),
            (ended.Text(OrchestratorPrefix + "source"), ended.Text(OrchestratorPrefix + "record_id"), ended.Text(OrchestratorPrefix + "job_state"),
                ended.Text(OrchestratorPrefix + "job_source"), ended.Text(OrchestratorPrefix + "url")));
        // At the start nobody knew how the job would end.
        Assert.All(records.Take(2), record => Assert.Null(record.Text(OrchestratorPrefix + "job_state")));
        Assert.DoesNotContain(records, record => record.TryGetProperty(OrchestratorPrefix + "raw", out _));
        Assert.All(Model.Requests, request => Assert.DoesNotMatch("Argument|Export", request.Url));
        Assert.Contains(_server.Headers, header => header == (robot ? "Bearer first 71" : "Bearer external 71"));

        step.From = new(_ => At("2018-03-05T18:27:38Z"));
        step.To = null;
        Assert.Equal(["job.faulted"], Read(step).Records.Select(record => record.Kind()));
        Assert.Equal(End, Read(step).Until);
    }

    [Theory]
    [InlineData("cloud")]
    [InlineData("standalone")]
    public void ThePublishedTenantAuditNamesWhoDidWhat(string deployment)
    {
        Publish("tenant-audit", "value", Model.TenantAudits);
        var (records, _) = Read(new ReadOrchestratorAuditEvents
        {
            From = new(_ => At("2018-03-05T18:20:11.9Z")), OrchestratorUrl = _server.Address(deployment), IncludeRawRecord = true
        });
        Assert.Equal(["48213", "48214"], records.Select(record => record.Text(OrchestratorPrefix + "record_id")));
        var update = records[0];
        Assert.Equal(("orchestrator.audit", 3, "Reported", "admin"),
            (update.Kind(), update.GetProperty(Security + "category_uid").GetInt32(), update.Outcome(), update.Text("user.name")));
        Assert.Equal(("tenant_audit", "Assets", "Update", "User admin updated asset Limits", "Limits", "311"), (update.Text(OrchestratorPrefix + "source"),
            update.Text(OrchestratorPrefix + "component"), update.Text(OrchestratorPrefix + "action"), update.Text(OrchestratorPrefix + "message"),
            update.Text(OrchestratorPrefix + "entity_name"), update.Text(OrchestratorPrefix + "entity_id")));
        Assert.Equal("2018-03-05T18:21:40.0533333Z", records[1].Text(Security + "time"));
        var raw = JsonNode.Parse(update.Text(OrchestratorPrefix + "raw")!)!.AsObject();
        Assert.Equal(48213, (int)raw["Id"]!);
        Assert.False(raw.ContainsKey("Parameters"));
        Assert.Contains(Model.Requests, request => request.Body.Contains("scope=OR.Default"));
    }

    [Theory]
    [InlineData("cloud", null)]
    [InlineData("standalone", "default")]
    public void ThePublishedOrganizationAuditHasAnIdOfItsOwn(string deployment, string? organization)
    {
        Publish("organization-audit", "results", Model.OrganizationAudits);
        var step = new ReadOrchestratorAuditEvents
        {
            Source = OrchestratorEventSource.OrganizationAudit, From = new(_ => At("2021-10-14T00:00:00Z")),
            OrchestratorUrl = _server.Address(deployment), Organization = organization!
        };
        var (records, _) = Read(step);
        Assert.Equal(["2021-10-14T12:41:00.3268964Z", "2021-10-14T13:10:15.1964174Z"], records.Select(record => record.Text(Security + "time")));
        Assert.All(records, record => Assert.Equal(("orchestrator.organization_audit", "Cis", "User", "Login", "System Administrator", null), (record.Kind(),
            record.Text(OrchestratorPrefix + "service"), record.Text(OrchestratorPrefix + "component"), record.Text(OrchestratorPrefix + "action"),
            record.Text("user.name"), record.Text(OrchestratorPrefix + "record_id"))));
        Assert.Distinct(records.Select(record => record.Text(Security + "id")));
        Assert.Equal(records.Select(record => record.Text(Security + "id")), Read(step).Records.Select(record => record.Text(Security + "id")));
        Assert.Contains(Model.Requests, request => request.Body.Contains("scope=PM.Audit.Read"));
        Assert.Contains(Model.Requests, request => request.Url.StartsWith(deployment == "cloud" ? "/acme/audit_/api/auditlogs?" : "/default/audit_/api/auditlogs?"));
    }

    [Fact]
    public void ThePublishedUnifiedAuditSaysWhetherTheActionSucceeded()
    {
        Publish("unified-audit", "auditEvents", Model.UnifiedAudits);
        Model.AddUnifiedAudit(At("2025-03-24T18:36:00Z"))["status"] = 1;
        var (records, _) = Read(new ReadOrchestratorAuditEvents
        {
            Source = OrchestratorEventSource.UnifiedOrganizationAudit, From = new(_ => At("2025-03-24T00:00:00Z")), OrchestratorUrl = _server.Address("cloud")
        });
        Assert.Equal(["Closed", "Faulted"], records.Select(record => record.Outcome()));
        var record = records[0];
        Assert.Equal(("5a4e2f0c-73a1-4b0e-8e6e-3c0b7c8f3d10", "Identity", "Group", "Update", "Sample Admin updated the group Auditors"),
            (record.Text(OrchestratorPrefix + "record_id"), record.Text(OrchestratorPrefix + "service"), record.Text(OrchestratorPrefix + "component"),
                record.Text(OrchestratorPrefix + "action"), record.Text(OrchestratorPrefix + "message")));
        Assert.Equal(("Sample Admin", "admin@example.com", "192.0.2.10", "DefaultTenant", "0d5c1f7e-9b1d-4d1f-8a35-1f6ad3a2c611"),
            (record.Text("user.name"), record.Text(OrchestratorPrefix + "user_email"), record.Text(OrchestratorPrefix + "client_ip"),
                record.Text(TenantName), record.Text(OrganizationId)));
    }

    [Fact]
    public void AnIdWithDigitsLikeACardNumberStaysWhole()
    {
        const string id = "abcdefab-4642-4355-3000-2975abcdefab", card = "4111 1111 1111 1111", masked = "411111******1111";
        Assert.NotEqual(id, ValueRedaction.Default.Redact(id));
        Model.AddJob(End.AddMinutes(-3))["Key"] = id;
        Model.AddAudit(End.AddMinutes(-3))["EntityId"] = id;
        Model.AddAudit(End.AddMinutes(-2))["EntityId"] = card;
        Model.AddUnifiedAudit(End.AddMinutes(-3), id)["organizationId"] = id;
        Model.AddUnifiedAudit(End.AddMinutes(-2), card)["organizationId"] = card;
        ReadOrchestratorAuditEvents Audit(OrchestratorEventSource source) =>
            new() { Source = source, From = new(_ => End.AddMinutes(-5)), OrchestratorUrl = _server.Address("cloud") };

        Assert.Equal(id, Read(new ReadJobEvents { FolderPath = "71", From = new(_ => End.AddMinutes(-5)), OrchestratorUrl = _server.Address("cloud") }).Records.Single().Text(JobKey));
        Assert.Equal([id, masked], Read(Audit(OrchestratorEventSource.TenantAudit)).Records.Select(record => record.Text(OrchestratorPrefix + "entity_id")));
        Assert.Equal([(id, id), (masked, masked)], Read(Audit(OrchestratorEventSource.UnifiedOrganizationAudit)).Records
            .Select(record => (record.Text(OrchestratorPrefix + "record_id"), record.Text(OrganizationId))));
    }

    [Fact]
    public void TheRawRecordPassesTheRedactionAndNeverHoldsArguments()
    {
        var audit = Model.AddOrganizationAudit(End.AddMinutes(-1), "Ada changed a job");
        audit["auditLogDetails"] = """{"password":"secret-marker","job":{"InputArguments":{"a":"input-marker"},"text":"{\"outputArguments\":\"output-marker\",\"kept\":1}"}}""";
        Model.AddOrganizationAudit(End.AddMinutes(-2), "long")["auditLogDetails"] = new string('x', 5000);
        var (records, _) = Read(new ReadOrchestratorAuditEvents
        {
            Source = OrchestratorEventSource.OrganizationAudit, From = new(_ => End.AddMinutes(-5)), OrchestratorUrl = _server.Address("cloud"), IncludeRawRecord = true
        });
        Assert.True(records[0].GetProperty(OrchestratorPrefix + "raw_omitted").GetBoolean());
        Assert.Null(records[0].Text(OrchestratorPrefix + "raw"));
        string raw = records[1].Text(OrchestratorPrefix + "raw")!;
        Assert.DoesNotContain("marker", raw);
        Assert.Contains("kept", raw);
        Assert.DoesNotContain("ada@example.com", raw);
        Assert.Equal("ada@example.com", records[1].Text(OrchestratorPrefix + "user_email"));
    }

    [Fact]
    public void ALongMessageLosesItsEndAndASecretIsMasked()
    {
        _server.Job.ProjectSettings[SuperExtensionsSettingKeys.RedactionPolicy] = """{"patterns":["ACCT-[0-9]+"]}""";
        Model.AddAudit(End.AddMinutes(-1))["OperationText"] = "Changed ACCT-778812 " + new string('y', 600);
        var record = Assert.Single(Read(new ReadOrchestratorAuditEvents { From = new(_ => End.AddMinutes(-5)), Scope = "OR.Audit.Read" }).Records);
        string message = record.Text(OrchestratorPrefix + "message")!;
        Assert.Equal(512, message.Length);
        Assert.EndsWith("y...", message);
        Assert.DoesNotContain("778812", message);
    }

    [Fact]
    public void AStoppedRunLeavesNoGapAndTheNextOneSendsNothingTwiceThatItKnows()
    {
        UseSplunk();
        for (int i = 0; i < 700; i++) Model.AddAudit(End.AddMinutes(-60).AddSeconds(i));
        Model.AddAsset("SuperAuditForwarder", "{}");
        // Splunk confirms the first batch and refuses everything after it.
        _splunk.OnAccepted = () => _splunk.TokenDisabled = _splunk.Indexed.Count(item => item.Field("event_name") == "orchestrator.audit") >= 200;
        Assert.Null(Run(Forward()));
        var (count, completed) = Assert.Single(_results);
        Assert.False(completed);
        Assert.InRange(count, 0, 512);
        Assert.Equal("{}", Checkpoint);
        Assert.True(Warned("SUPER-D040"));

        _splunk.OnAccepted = null;
        _splunk.TokenDisabled = false;
        Assert.Null(Run(Forward()));
        Assert.Equal((700, true), _results[1]);
        string[] Ids(IEnumerable<string?> all) => [.. all.OfType<string>().Order()];
        var file = Ids(Sent.Select(record => record.Text(Security + "id")));
        var splunk = Ids(_splunk.Indexed.Where(item => item.Field("event_name") == "orchestrator.audit").Select(item => item.Id));
        Assert.Equal(700, splunk.Distinct().Count());
        Assert.Equal(splunk.Distinct(), file.Distinct());
        // A receiver removes the repeated ones by their ID.
        Assert.True(file.Length > 700);

        // The third run reads the overlap again and knows what was sent.
        var saved = Checkpoint;
        Assert.Null(Run(Forward()));
        Assert.Equal((0, true), _results[2]);
        Assert.Equal(file.Length, Sent.Length);
        Assert.Equal(saved, Checkpoint);
    }

    [Theory]
    [InlineData(OrchestratorEventSource.TenantAudit)]
    [InlineData(OrchestratorEventSource.OrganizationAudit)]
    [InlineData(OrchestratorEventSource.UnifiedOrganizationAudit)]
    public void AStoppedBacklogContinuesAfterItsLastPart(OrchestratorEventSource source)
    {
        const int All = 6000;
        UseSplunk();
        Model.AddAsset("SuperAuditForwarder", "{}");
        for (int i = 0; i < All; i++)
        {
            var time = End.AddHours(-20).AddSeconds(i * 10);
            if (source == OrchestratorEventSource.TenantAudit) Model.AddAudit(time);
            else if (source == OrchestratorEventSource.OrganizationAudit) Model.AddOrganizationAudit(time, "entry " + i);
            else Model.AddUnifiedAudit(time);
        }
        string[] Indexed() => [.. _splunk.Indexed.Where(item => item.Field("event_name")!.StartsWith("orchestrator.")).Select(item => item.Id!)];
        // The destination fails close to the end.
        _splunk.OnAccepted = () => _splunk.TokenDisabled = Indexed().Length >= 5300;
        ForwardOrchestratorEvents Step() => Forward(source, source == OrchestratorEventSource.TenantAudit ? null : _server.Address("cloud"));
        Assert.Null(Run(Step()));
        Assert.False(_results[0].Completed);
        Assert.NotEqual("{}", Checkpoint);

        _splunk.OnAccepted = null;
        _splunk.TokenDisabled = false;
        Assert.Null(Run(Step()));
        Assert.True(_results[1].Completed);
        Assert.InRange(_results[1].Count, 1, 3500);
        Assert.Equal(All, Indexed().Distinct().Count());
    }

    [Fact]
    public void ACheckpointAfterTheTimeOfTheServerIsReportedAndNotSkipped()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-5));
        var time = Model.Now;
        // The clock of the server is 12 hours ahead during one run.
        Model.Now = time.AddHours(12);
        Assert.Null(Run(Forward()));
        var saved = Checkpoint;
        Model.Now = time.AddMinutes(15);
        Model.AddAudit(End.AddMinutes(-5));
        int requests = Model.Requests.Count;
        Assert.Null(Run(Forward()));
        Assert.Equal([(1, true), (0, false)], _results);
        Assert.True(Warned("SUPER-D041"));
        Assert.Equal(saved, Checkpoint);
        // The time of the server and the checkpoint.
        Assert.Equal(requests + 2, Model.Requests.Count);

        Model.Assets[0]["StringValue"] = "{}";
        var step = Forward();
        step.Start = new(_ => time.AddMinutes(-1));
        Assert.Null(Run(step));
        Assert.Equal((1, true), _results[2]);
        Assert.Equal(2, Sent.Length);
    }

    [Fact]
    public void TheOverlapFindsARecordThatWasStoredLate()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-5));
        Assert.Null(Run(Forward()));
        Model.Now = Model.Now.AddMinutes(15);
        // The first one was stored after the first run had passed its time.
        var late = Model.AddAudit(End.AddMinutes(-15).AddMinutes(-9));
        Model.AddAudit(End.AddMinutes(-15).AddMinutes(-11));
        Model.AddAudit(End.AddMinutes(-1));
        Assert.Null(Run(Forward()));
        Assert.Equal([(1, true), (2, true)], _results);
        Assert.Contains(Sent, record => record.Text(OrchestratorPrefix + "record_id") == late["Id"]!.ToString());
        Assert.Equal(3, Sent.Length);
    }

    [Fact]
    public void EachEventOfAJobIsSentOnceWhileTheJobChanges()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        var job = Model.AddJob(End.AddMinutes(-2), id: 5);
        Assert.Null(Run(Forward(OrchestratorEventSource.Jobs)));
        void Later(string field, string state)
        {
            Model.Now = Model.Now.AddMinutes(4);
            job[field] = OrchestratorModel.Time(End.AddMinutes(-1));
            job["State"] = state;
            Assert.Null(Run(Forward(OrchestratorEventSource.Jobs)));
        }
        Later("StartTime", "Running");
        // A state that is not final has no event, also with an end time.
        Later("EndTime", "Suspended");
        Later("StartTime", "Running");
        Later("EndTime", "Successful");
        Assert.Equal(["job.created", "job.started", "job.started", "job.completed"], Sent.Select(record => record.Kind()));
        Assert.Equal([1, 1, 0, 1, 1], _results.Select(result => result.Count));
        Assert.All(_results, result => Assert.True(result.Completed));
        Assert.Contains(_server.Headers, header => header.EndsWith(" Finance"));
    }

    [Fact]
    public void ARateLimitDelaysTheForwarderAndTheWindowCompletes()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        for (int i = 0; i < 150; i++) Model.AddAudit(End.AddMinutes(-60).AddSeconds(i));
        _server.RetryAfter = "1";
        var refused = new HashSet<string>();
        // Each kind of request is refused once, also the change of the checkpoint.
        Model.Before = url => refused.Add(url) && !url.Contains("connect") ? (429, "{}") : null;
        var started = Environment.TickCount64;
        Assert.Null(Run(Forward()));
        Assert.Equal((150, true), Assert.Single(_results));
        Assert.Equal(6, refused.Count);
        Assert.True(Environment.TickCount64 - started >= 5500);
        Assert.Equal(150, Sent.Select(record => record.Text(Security + "id")).Distinct().Count());
    }

    [Fact]
    public void TwoForwardersWithOneCheckpointLoseNothingAndSayWhatIsWrong()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-10));
        Assert.Null(Run(Forward()));
        Model.Now = Model.Now.AddMinutes(5);
        Model.AddAudit(End.AddMinutes(-4));
        Model.AddAudit(End.AddMinutes(-1));
        // Another job saves its own position while this one reads. It has sent the first of the two new events.
        string other = Checkpoint.Replace(OrchestratorModel.Time(End.AddMinutes(-5)).Replace(".0000000", ""), OrchestratorModel.Time(End.AddMinutes(-3)).Replace(".0000000", ""));
        Assert.NotEqual(other, Checkpoint);
        Model.After = url => { if (url.Contains("$skip=0&") && url.Contains("AuditLogs")) Model.Assets[0]["StringValue"] = other; };
        Assert.Null(Run(Forward()));
        Assert.Equal((2, false), _results[1]);
        Assert.True(Warned("SUPER-D041"));
        // The position of the other job stays. The next run starts there and sends the rest.
        Assert.Equal(other, Checkpoint);
        Model.After = null;
        Assert.Null(Run(Forward()));
        Assert.True(_results[2].Completed);
        Assert.Equal(Model.TenantAudits.Select(item => item["Id"]!.ToString()).Order(),
            Sent.Select(record => record.Text(OrchestratorPrefix + "record_id")).Distinct().Order());
    }

    [Fact]
    public void BeyondTheLimitOfTheCheckpointEventsAreRepeatedAndNotLost()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        for (int i = 0; i < OrchestratorCheckpoint.MaxSent + 50; i++) Model.AddAudit(End.AddMinutes(-50).AddMilliseconds(i * 200));
        ForwardOrchestratorEvents Long()
        {
            var step = Forward();
            step.OverlapMinutes = 60;
            return step;
        }
        Assert.Null(Run(Long()));
        Assert.True(Warned("SUPER-D042"));
        Assert.Equal((OrchestratorCheckpoint.MaxSent + 50, true), _results[0]);
        Assert.InRange(Checkpoint.Length, 200_000, 300_000);
        Model.Now = Model.Now.AddMinutes(2);
        Assert.Null(Run(Long()));
        Assert.Equal((50, true), _results[1]);
        Assert.Equal(OrchestratorCheckpoint.MaxSent + 50, Files.Split('\n').Where(line => line.Contains("tenant_audit"))
            .Select(line => JsonNode.Parse(line)![Security + "id"]!.GetValue<string>()).Distinct().Count());
    }

    [Fact]
    public void AStepBeginsWhereItIsToldAndACheckpointTakesPrecedence()
    {
        Model.AddAsset("SuperAuditForwarder", " ");
        Model.AddAudit(End.AddHours(-30));
        Model.AddAudit(End.AddHours(-23));
        var step = Forward();
        step.Start = new(_ => End.AddDays(-2));
        Assert.Null(Run(step));
        Assert.Null(Run(step));
        Assert.Equal([(2, true), (0, true)], _results);
        Model.Assets[0]["StringValue"] = "{}";
        Assert.Null(Run(Forward()));
        // One day is the default.
        Assert.Equal((1, true), _results[2]);
        // A second run in the same minute has nothing to read.
        int requests = Model.Requests.Count;
        Model.Now = Model.Now.AddSeconds(-1);
        Assert.Null(Run(Forward()));
        Assert.Equal((0, true), _results[3]);
        Assert.Equal(requests + 2, Model.Requests.Count);
    }

    [Theory]
    [InlineData("not a checkpoint", "is not a checkpoint")]
    [InlineData("""{"Version":2,"Stream":"x","To":"2026-12-01T00:00:00Z","Sent":[]}""", "is not a checkpoint")]
    [InlineData("""{"Version":1,"Stream":"x","To":"yesterday","Sent":[]}""", "is not a checkpoint")]
    [InlineData("""{"Version":1,"Stream":"x","To":"2026-12-01T00:00:00Z","Sent":[]}""", "belongs to another source")]
    public void AForeignCheckpointStopsTheStep(string text, string message)
    {
        Model.AddAsset("SuperAuditForwarder", text);
        Model.AddAudit(End.AddMinutes(-10));
        var error = Run(Forward());
        Assert.Contains(message, Assert.IsType<InvalidOperationException>(error).Message);
        Assert.Empty(Sent);
        Assert.Equal(text, Checkpoint);
    }

    [Fact]
    public void EachSourceHasItsOwnCheckpointAndIdentity()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddOrganizationAudit(End.AddMinutes(-10), "Ada signed in");
        // The application needs a second token, because the audit scope gives no access to a folder.
        Assert.Null(Run(Forward(OrchestratorEventSource.OrganizationAudit, _server.Address("cloud"))));
        Assert.Equal((1, true), Assert.Single(_results));
        Assert.Equal(["PM.Audit.Read", "OR.Default"], Model.Requests.Where(request => request.Body.Contains("grant_type"))
            .Select(request => request.Body.Split('&').Single(part => part.StartsWith("scope="))[6..]));
        Assert.Contains("belongs to another source", Run(Forward())!.Message);
        // The Robot can keep the checkpoint instead.
        var step = Forward(OrchestratorEventSource.OrganizationAudit, _server.Address("cloud"));
        step.CheckpointScope = "OR.Assets";
        Model.Now = Model.Now.AddMinutes(5);
        Assert.Null(Run(step));
        Assert.Equal((0, true), _results[1]);
        Assert.Contains(_server.Robot.Provider.Tokens, token => token.Scope == "OR.Assets");
    }

    public static TheoryData<string> NoDestination => ["off", "no initializer", "runs only", "unusable", "kill switch"];

    [Theory]
    [MemberData(nameof(NoDestination))]
    public void WithoutADestinationThatConfirmsNothingIsRead(string reason)
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        if (reason == "off") RobotJob.Set("ENABLED", null);
        if (reason == "runs only")
        {
            // Standard output takes only the start and the end of a run by default.
            if (OperatingSystem.IsWindows()) return;
            RobotJob.Set("FILE_DIRECTORY", null);
            RobotJob.Set("STANDARD_OUTPUT_ENABLED", "true");
        }
        if (reason == "unusable")
        {
            RobotJob.Set("SPLUNK_URL", _splunk.Address);
            RobotJob.Set("SPLUNK_TOKEN", null);
        }
        if (reason == "kill switch") Environment.SetEnvironmentVariable(RunConfiguration.DisableKey, "true");
        var step = Forward();
        if (reason == "no initializer") Assert.Null(_server.Job.Run(step));
        else
        {
            Assert.Null(Run(step));
            Assert.Equal((0, false), Assert.Single(_results));
        }
        Assert.Empty(Model.Requests);
        Assert.Empty(_server.Robot.Provider.Tokens);
        Assert.True(Warned("SUPER-D040") || reason == "kill switch");
        Assert.Equal("{}", Checkpoint);
    }

    // A later event of the run can have its result first. Then as many events are confirmed as the step waits for, but
    // not the ones that it sent. Without this difference the checkpoint would pass events that never arrived.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCheckpointWaitsForTheEventsOfItsOwnStep(bool arrives)
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-10));
        var sink = new Overtaken(arrives);
        Assert.Null(Run(new SecurityEventForwarder(new SecuritySettings { Enabled = true, Destinations = [new(sink.Open)] }), Forward()));
        Assert.Equal((arrives ? 1 : 0, arrives), Assert.Single(_results));
        Assert.Equal(arrives, Checkpoint != "{}");
        Assert.Equal(!arrives, Warned("SUPER-D040"));
    }

    /// <summary>Confirms a record of Orchestrator only after an event that followed it.</summary>
    private sealed class Overtaken(bool arrives) : IConfirmingSink
    {
        private static readonly IReadOnlySet<int> All = new HashSet<int>(), None = new HashSet<int> { 0 };
        private readonly TaskCompletionSource<IReadOnlySet<int>> _record = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SinkPipeline _pipeline = null!;

        internal SinkPipeline Open() => _pipeline = new(this, new() { BatchSize = 1 });

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Hurry(long until) { }

        public ValueTask<Task<IReadOnlySet<int>>> SendAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            var item = Assert.Single(batch);
            if (item.Name == "later" || !item.Properties["Record"].Contains(SecurityRecord.TenantAuditKind)) return new(Task.FromResult(All));
            _ = OvertakeAsync();
            return new(_record.Task);
        }

        private async Task OvertakeAsync()
        {
            // The step has to wait for its own event alone at first. After that it looks every 20 milliseconds.
            await Task.Delay(250);
            long before = _pipeline.ExportedCount;
            _pipeline.TryEnqueue(new("later"));
            while (_pipeline.ExportedCount == before) await Task.Delay(1);
            await Task.Delay(250);
            _record.SetResult(arrives ? All : None);
        }
    }

    [Fact]
    public async Task ACanceledStepEndsSoonAndKeepsTheCheckpoint()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-10));
        _server.RetryAfter = "60";
        using var waiting = new SemaphoreSlim(0);
        Model.Before = url =>
        {
            if (!url.Contains("$skip=0&") || !url.Contains("AuditLogs")) return null;
            waiting.Release();
            return (429, "{}");
        };
        var root = SecurityActivityTests.Job(Forward());
        var ended = new TaskCompletionSource<ActivityInstanceState>();
        var application = new WorkflowApplication(root) { Completed = args => ended.TrySetResult(args.CompletionState) };
        application.Extensions.Add((UiPath.Robot.Activities.Api.IExecutorRuntime)(object)_server.Robot);
        application.Run();
        Assert.True(await waiting.WaitAsync(Limit));
        application.BeginCancel(application.EndCancel, null);
        Assert.Equal(ActivityInstanceState.Canceled, await ended.Task.WaitAsync(Limit));
        Assert.Equal("{}", Checkpoint);
        Assert.Empty(Sent);
    }

    [Fact]
    public void AFailedRequestFailsTheStepWithoutDetails()
    {
        Model.AddAsset("SuperAuditForwarder", "{}");
        Model.AddAudit(End.AddMinutes(-10));
        Model.Before = url => url.Contains("$skip=0&") && url.Contains("AuditLogs") ? (403, """{"message":"tenant-detail"}""") : null;
        var error = Run(Forward())!;
        Assert.IsType<Super.Orchestrator.OrchestratorException>(error);
        Assert.DoesNotContain("tenant-detail", error.ToString());
        Model.Before = url => url.Contains("Assets(") ? (500, "{}") : null;
        Assert.Contains("HTTP 500", Run(Forward())!.Message);
        // The events were sent and the checkpoint is unknown, so the next run repeats them under the same ID.
        Model.Before = null;
        Assert.Null(Run(Forward()));
        Assert.Equal(2, Sent.Length);
        Assert.Single(Sent.Select(record => record.Text(Security + "id")).Distinct());
    }

    [Fact]
    public void WrongInputsNameTheInput()
    {
        void Fails(string part, Action<ForwardOrchestratorEvents> change)
        {
            var step = Forward();
            change(step);
            Assert.Contains(part, Run(step)!.Message);
        }
        Fails("overlap", step => step.OverlapMinutes = 0);
        Fails("overlap", step => step.OverlapMinutes = 1441);
        Fails("needs a scope", step => step.Scope = null);
        Fails("needs an Orchestrator URL", step => step.Source = OrchestratorEventSource.UnifiedOrganizationAudit);
        Fails("HTTPS address", step => step.OrchestratorUrl = "http://orch.example");
        Fails("name of a checkpoint", step => step.CheckpointAsset = " ");
        Fails("of the folder with the checkpoint", step => step.CheckpointFolder = "0");
        Fails("with the jobs", step => (step.Source, step.FolderPath) = (OrchestratorEventSource.Jobs, " "));
        Fails("Select the folder", step => (step.Source, step.FolderPath) = (OrchestratorEventSource.Jobs, new()));
        Fails("Select a source", step => step.Source = (OrchestratorEventSource)9);
        Fails("name or the ID of the organization", step => (step.Source, step.OrchestratorUrl) = (OrchestratorEventSource.OrganizationAudit, _server.Address("standalone")));
        Assert.Throws<InvalidWorkflowException>(() => Read(new ReadOrchestratorAuditEvents { Source = OrchestratorEventSource.Jobs, From = new(_ => End) }));
        Assert.Throws<ArgumentException>(() => Read(new ReadOrchestratorAuditEvents { From = new(_ => default), Scope = "x" }));
        Assert.Equal((0, End), (Read(new ReadOrchestratorAuditEvents { From = new(_ => End), Scope = "x" }).Records.Length, End));
        Assert.Empty(Sent);
    }

    // A SIEM removes duplicates by this ID, so it never changes for one event.
    [Fact]
    public void TheIdOfAnEventIsStable()
    {
        var id = OrchestratorRecords.CreateId("https://orch.example/odata/Jobs", "125161", "job.created", At("2018-01-15T18:18:01.623Z"));
        Assert.Equal("3018dbd4-d691-8183-a837-6ca468738472", id.ToString());
        Assert.Equal('8', id.ToString()[14]);
        Assert.Contains(id.ToString()[19], "89ab");
    }
}
