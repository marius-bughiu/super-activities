using System.Activities;
using System.Activities.Statements;
using System.IO.Compression;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Audit.Activities;
using Super.Extensions;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class ProvenanceDeliveryTests
{
    private const string Kind = TelemetrySchema.Prefix + "job.provenance";
    private const string Expected = """
        {"bomFormat":"CycloneDX","specVersion":"1.6","components":[
          {"type":"file","name":"Private.Unloaded.Package","version":"1.0.0.0",
           "hashes":[{"alg":"SHA-256","content":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]},
          {"type":"file","name":"Super.Audit.Activities","version":"0.0.0.0",
           "hashes":[{"alg":"SHA-256","content":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}]}
        ]}
        """;

    [Fact]
    public void FilteredActivitiesStillDeliverJobAssembliesAndDriftLinkedToRunStart()
    {
        // The last group passes Luhn. The typed identities inside Record must still
        // agree with the job and trace dimensions after both sink policy checks.
        var jobId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-000000000000");
        using var project = new Project();
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings { EventName = "Step" }, sink);
        var observer = new Observer();
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"exclude":["*"]}"""
        });
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { RobotName = "PrivateRobotLabel", AdditionalEvents = WorkflowEvents.Lifecycle },
                new SuperInitialize(),
                new GetJobProvenance { ExpectedSbom = Expected }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root,
            [new JobProvenanceExtension(), client, observer], projectSettings: settings);
        invoker.Extensions.Add(TestRobot.Create(project.Content, settings, jobId));
        invoker.Invoke(WorkflowTestHost.Timeout);

        // The root must flush the explicit records before the host disposes its client.
        var run = Assert.Single(observer.Starts).Run;
        var id = run.ProvenanceId;
        Assert.NotEqual(Guid.Empty, id);
        Assert.True(run.Volume.Filtered > 0);
        Assert.Equal(0, client.DroppedEventCount);
        Assert.Equal(observer.Records.Select(r => r.Name), sink.Sent.Select(r => r.Name));
        Assert.Equal(Kind, sink.Sent[0].Name);
        foreach (var (original, delivered) in observer.Records.Zip(sink.Sent))
        {
            var fields = delivered.Properties;
            Assert.Equal(5, fields.Count);
            Assert.Equal(id.ToString("D"), fields[Kind + ".id"]);
            Assert.Equal(jobId.ToString("D"), fields[TelemetryConventions.JobKey]);
            Assert.Equal(jobId.ToString("N"), fields[TelemetryConventions.TraceId]);
            Assert.Equal(run.WorkflowInstanceId.ToString("D"), fields[TelemetryConventions.WorkflowInstanceId]);
            Assert.Equal(original.Properties["Record"], fields["Record"]);
            var record = JsonSerializer.Deserialize<JsonElement>(fields["Record"]);
            Assert.Equal(delivered.Name, record.GetProperty("type").GetString());
            Assert.Equal("1.0.0", record.GetProperty("schemaVersion").GetString());
            Assert.Equal(id, record.GetProperty("provenanceId").GetGuid());
            Assert.Equal(original.EventTime, record.GetProperty("eventTime").GetDateTime());
            Assert.DoesNotContain("PrivateCache", fields["Record"]);
            Assert.DoesNotContain("PrivateRobotLabel", fields["Record"]);
            Assert.DoesNotContain("Private.Unloaded.Package", fields["Record"]);
        }

        var header = Data(Assert.Single(sink.Sent, e => e.Name == Kind));
        var job = header.GetProperty("job");
        Assert.Equal(jobId, job.GetProperty("jobId").GetGuid());
        Assert.Equal(jobId.ToString("N"), job.GetProperty("traceId").GetString());
        Assert.Equal(run.WorkflowInstanceId, job.GetProperty("workflowInstanceId").GetGuid());
        Assert.False(job.TryGetProperty("userName", out _));
        Assert.False(job.TryGetProperty("projectDirectory", out _));
        var package = job.GetProperty("package");
        Assert.Equal("Invoice.Worker", package.GetProperty("id").GetString());
        Assert.Equal("1.2.3", package.GetProperty("version").GetString());
        Assert.Equal("unsigned", package.GetProperty("signature").GetString());
        Assert.Equal(Digest(project.Archive), package.GetProperty("sha256").GetString());

        var assemblies = sink.Sent.Where(e => e.Name == Kind + ".assembly").Select(Data).ToArray();
        Assert.Equal(header.GetProperty("initialCount").GetInt32(), assemblies.Length);
        Assert.Equal(Enumerable.Range(0, assemblies.Length), assemblies.Select(a => a.GetProperty("index").GetInt32()));
        foreach (var type in new[] { typeof(JobProvenanceExtension), typeof(AppInsightsActivityExtension) })
        {
            var name = type.Assembly.GetName();
            var identity = Assert.Single(assemblies.Select(a => a.GetProperty("assembly")),
                item => item.GetProperty("name").GetString() == name.Name);
            Assert.Equal(name.Version!.ToString(), identity.GetProperty("version").GetString());
            Assert.Equal(Digest(type.Assembly.Location), identity.GetProperty("sha256").GetString());
        }

        var drift = Data(Assert.Single(sink.Sent, e => e.Name == Kind + ".drift"));
        Assert.Equal(assemblies.Length - 1, drift.GetProperty("added").GetInt32());
        Assert.Equal(1, drift.GetProperty("changed").GetInt32());
        Assert.Equal(1, drift.GetProperty("removed").GetInt32());
        Assert.False(drift.GetProperty("truncated").GetBoolean());
        Assert.Equal(4, drift.EnumerateObject().Count());
        Assert.Equal(assemblies.Length + 2, sink.Sent.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DiscoveredCollectorHonorsSinkSwitchAndKeepsSbomAndSnapshotOutOfArguments(bool enabled)
    {
        using var project = new Project();
        using var sink = new RecordingSink();
        var options = new AppInsightsSettings { Enabled = enabled, CaptureArguments = true };
        var observer = new Observer();
        var settings = new Settings(new()
        {
            [SuperExtensionsSettingKeys.CaptureOutputArguments] = true,
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"id":"audit","patterns":["Invoice[.]Worker"]}""",
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"successPercent":100,"exclude":[]}"""
        });
        var result = new Variable<string>("Snapshot");
        var query = new GetJobProvenance { ExpectedSbom = Expected, Record = result };
        var root = new Sequence { Variables = { result }, Activities = { new SuperInitialize(), query } };
        // The manifest supplies Audit. The host supplies the App Insights instance so
        // the extension never opens an Azure Monitor connection.
        using (var client = AppInsights.Create(options, sink))
        {
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [client, observer],
                captureArguments: true, projectSettings: settings);
            invoker.Extensions.Add(TestRobot.Create(project.Content, settings));
            invoker.Invoke(WorkflowTestHost.Timeout);
        }

        Assert.Single(observer.Records, r => r.Name == Kind + ".drift");
        if (!enabled)
        {
            Assert.Empty(sink.Sent);
            return;
        }

        Assert.Single(sink.Sent, e => e.Name == Kind + ".drift");
        var header = Data(Assert.Single(sink.Sent, e => e.Name == Kind));
        Assert.Equal("[redacted]", header.GetProperty("job").GetProperty("package").GetProperty("id").GetString());
        var step = Assert.Single(sink.Sent, e => e.Name == "Activity" && e.Properties["ActivityId"] == query.Id);
        Assert.DoesNotContain(step.Properties.Keys, key => key.StartsWith("Arg.", StringComparison.Ordinal));
        Assert.DoesNotContain(sink.Sent, e => e.Properties.ContainsKey(TelemetryConventions.JobKey));
        Assert.DoesNotContain(sink.Sent.SelectMany(e => e.Properties.Values),
            value => value.Contains("Private.Unloaded.Package") || value.Contains(Kind + ".snapshot"));
    }

    [Fact]
    public void NumericHmacPatternTokenizesPackageTextOnceAndPreservesTypedRecordFields()
    {
        const string packageId = "Invoice.Worker58419";
        var key = Enumerable.Repeat((byte)42, 32).ToArray();
        using var credential = new NetworkCredential("", Convert.ToBase64String(key)).SecurePassword;
        var configuration = new Dictionary<string, string>
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] =
                """{"id":"audit","mode":"hmac","patterns":["[0-9]+"]}""",
            [SuperExtensionsSettingKeys.RedactionHmacKey] = "asset:AuditKey"
        };
        var credentials = new Dictionary<string, SecureString> { ["AuditKey"] = credential };
        var settings = new Settings(new() { [SuperExtensionsSettingKeys.VolumePolicy] = """{"exclude":["*"]}""" });
        var snapshots = new List<string>();
        var output = new Variable<string>("Snapshot");
        var root = new Sequence
        {
            Variables = { output },
            Activities =
            {
                new SuperInitialize
                {
                    Configuration = new InArgument<Dictionary<string, string>>(_ => configuration),
                    Credentials = new InArgument<Dictionary<string, SecureString>>(_ => credentials)
                },
                new GetJobProvenance { ExpectedSbom = Expected, Record = output },
                new AddToCollection<string>
                {
                    Collection = new InArgument<ICollection<string>>(_ => snapshots),
                    Item = output
                }
            }
        };
        using var project = new Project(packageId);
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var observer = new Observer();
        var jobId = Guid.Parse("813bc423-dc95-4196-9094-f0dca4d57a4e");
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root,
            [new JobProvenanceExtension(), client, observer], projectSettings: settings);
        invoker.Extensions.Add(TestRobot.Create(project.Content, settings, jobId));
        invoker.Invoke(WorkflowTestHost.Timeout);

        var snapshot = JsonSerializer.Deserialize<JsonElement>(Assert.Single(snapshots));
        var id = snapshot.GetProperty("provenanceId").GetGuid();
        var data = snapshot.GetProperty("data");
        var started = data.GetProperty("started").GetDateTime();
        var expectedHash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("58419"));
        string alias = "Invoice.Worker[hmac:" + Convert.ToHexString(expectedHash).ToLowerInvariant() + "]";
        Assert.Equal(alias, data.GetProperty("job").GetProperty("package").GetProperty("id").GetString());
        Assert.DoesNotContain(packageId, snapshot.GetRawText());
        Assert.Equal(observer.Records.Count, sink.Sent.Count);
        foreach (var (original, delivered) in observer.Records.Zip(sink.Sent))
        {
            var json = delivered.Properties["Record"];
            Assert.DoesNotContain(packageId, json);
            Assert.Equal(original.Properties["Record"], json);
            var record = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.Equal(new[] { "data", "eventTime", "provenanceId", "schemaVersion", "type" },
                record.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.Equal(delivered.Name, record.GetProperty("type").GetString());
            Assert.Equal("1.0.0", record.GetProperty("schemaVersion").GetString());
            Assert.Equal(id, record.GetProperty("provenanceId").GetGuid());
            var time = record.GetProperty("eventTime").GetDateTime();
            Assert.Equal(DateTimeKind.Utc, time.Kind);
            Assert.Equal(original.EventTime, time);
            if (delivered.Name == Kind) Assert.Equal(started, time);
        }

        var header = Data(Assert.Single(sink.Sent, e => e.Name == Kind));
        var job = header.GetProperty("job");
        Assert.Equal(jobId, job.GetProperty("jobId").GetGuid());
        Assert.Equal(jobId.ToString("N"), job.GetProperty("traceId").GetString());
        var package = job.GetProperty("package");
        Assert.Equal(alias, package.GetProperty("id").GetString());
        Assert.Equal(Digest(project.Archive), package.GetProperty("sha256").GetString());
        var assemblies = data.GetProperty("assemblies");
        var events = sink.Sent.Where(e => e.Name == Kind + ".assembly").Select(Data).ToArray();
        Assert.Equal(assemblies.GetArrayLength(), header.GetProperty("initialCount").GetInt32());
        Assert.Equal(assemblies.GetArrayLength(), events.Length);
        for (int i = 0; i < events.Length; i++)
        {
            Assert.Equal(i, events[i].GetProperty("index").GetInt32());
            Assert.True(events[i].GetProperty("initialLoad").GetBoolean());
            string? digest = events[i].GetProperty("assembly").GetProperty("sha256").GetString();
            Assert.Matches("^[0-9a-f]{64}$", digest);
            Assert.Equal(assemblies[i].GetProperty("sha256").GetString(), digest);
        }
        var drift = Data(Assert.Single(sink.Sent, e => e.Name == Kind + ".drift"));
        foreach (string field in new[] { "added", "removed", "changed" })
            Assert.Equal(data.GetProperty("drift").GetProperty(field).GetArrayLength(), drift.GetProperty(field).GetInt32());
    }

    [Fact]
    public void WithheldRecordFieldSuppressesWholeProvenanceEventsBeforeAnySink()
    {
        var settings = new Settings(new() { [SuperExtensionsSettingKeys.SensitiveNames] = "Record" });
        var root = new Sequence { Activities = { new SuperInitialize(), new GetJobProvenance { ExpectedSbom = Expected } } };
        using var sink = new RecordingSink();
        using var client = AppInsights.Create(new AppInsightsSettings(), sink);
        var observer = new Observer();
        new WorkflowInvoker(root).UseSuperExtensions(root, [new JobProvenanceExtension(), client, observer],
            projectSettings: settings).Invoke(WorkflowTestHost.Timeout);

        Assert.Empty(observer.Records);
        Assert.NotEmpty(sink.Sent);
        Assert.All(sink.Sent, e => Assert.Equal("Activity", e.Name));
    }

    private static JsonElement Data(RecordedEvent item) =>
        JsonSerializer.Deserialize<JsonElement>(item.Properties["Record"]).GetProperty("data");

    private static string Digest(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    private sealed class Observer : IWorkflowEventExtension, IRunRecordSink
    {
        public string Name => nameof(Observer);
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public bool AppliesTo(Activity activity) => false;
        public List<WorkflowEvent> Starts { get; } = [];
        public List<SinkEvent> Records { get; } = [];
        public void OnRunStarted(WorkflowEvent context) => Starts.Add(context);
        public void EnqueueRecord(SinkEvent record) => Records.Add(record);
    }

    private sealed class Project : IDisposable
    {
        private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory("PrivateCache");
        public string Content { get; }
        public string Archive { get; }

        public Project(string packageId = "Invoice.Worker")
        {
            var version = _cache.CreateSubdirectory(Path.Combine(packageId, "1.2.3"));
            Content = version.CreateSubdirectory("content").FullName;
            const string project = """
                {"dependencies":{"M.Super.Audit.Activities":"[1.0.0]","M.Super.AppInsights.Activities":"[2.0.0]"}}
                """;
            File.WriteAllText(Path.Combine(Content, "project.json"), project);
            Archive = Path.Combine(version.FullName, packageId + ".1.2.3.nupkg");
            using var archive = ZipFile.Open(Archive, ZipArchiveMode.Create);
            using (var spec = new StreamWriter(archive.CreateEntry(packageId + ".nuspec").Open()))
                spec.Write($"<package><metadata><id>{packageId}</id><version>1.2.3</version></metadata></package>");
            using var manifest = new StreamWriter(archive.CreateEntry("content/project.json").Open());
            manifest.Write(project);
        }

        public void Dispose() => _cache.Delete(recursive: true);
    }
}
