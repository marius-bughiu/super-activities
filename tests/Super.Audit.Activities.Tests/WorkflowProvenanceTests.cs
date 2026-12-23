using System.Activities;
using System.Activities.Statements;
using System.Collections.Concurrent;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class WorkflowProvenanceTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory("Super Audit ");
    private const string Kind = "io.github.marius_bughiu.super.job.provenance";
    private const string EmptyBom = """{"bomFormat":"CycloneDX","specVersion":"1.6","components":[]}""";

    [Fact]
    public void RepeatedInitializationAndMidJobLoadAppendToOneRecord()
    {
        var unloading = RunWithCollectibleAssembly();
        // Windows holds a mapped DLL until the collectible context is reclaimed.
        // Keep JIT locals and the workflow's Step closure outside this stack frame.
        for (int attempt = 0; unloading.IsAlive && attempt < 10; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(unloading.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference RunWithCollectibleAssembly()
    {
        var job = Guid.NewGuid();
        var project = Project("work");
        var receiver = new Receiver();
        var load = new AssemblyLoadContext("mid-job", isCollectible: true);
        try
        {
            var source = typeof(SuperInitialize).Assembly;
            var target = Path.Combine(project, "step.dll");
            File.Copy(source.Location, target);
            var (snapshot, invoker) = Workflow(receiver, project, job, () => load.LoadFromAssemblyPath(target));
            invoker.Invoke(TimeSpan.FromSeconds(15));

            var start = Assert.Single(receiver.Starts);
            Assert.NotEqual(Guid.Empty, start.ProvenanceId);
            var header = Assert.Single(receiver.Records, entry => entry.Name == Kind);
            var info = Read(header);
            Assert.Equal(start.ProvenanceId, info.GetProperty("provenanceId").GetGuid());
            Assert.Equal("1.0.0", info.GetProperty("schemaVersion").GetString());
            var details = info.GetProperty("data").GetProperty("job");
            Assert.Equal(job, details.GetProperty("jobId").GetGuid());
            Assert.Equal("unsigned", details.GetProperty("package").GetProperty("signature").GetString());
            Assert.Equal("Orders", details.GetProperty("package").GetProperty("id").GetString());
            Assert.False(string.IsNullOrEmpty(details.GetProperty("dotNetVersion").GetString()));
            Assert.False(string.IsNullOrEmpty(details.GetProperty("os").GetString()));
            Assert.Equal(JsonValueKind.Null, details.GetProperty("robotVersion").ValueKind);
            var assembly = Assert.Single(receiver.Records.Where(e => e.Name == Kind + ".assembly")
                .Select(e => Read(e).GetProperty("data")), data => !data.GetProperty("initialLoad").GetBoolean());
            Assert.Equal("Super.Extensions", assembly.GetProperty("assembly").GetProperty("name").GetString());
            Assert.Equal(Hash(target), assembly.GetProperty("assembly").GetProperty("sha256").GetString());
            var result = Assert.IsType<string>(snapshot.Value);
            Assert.DoesNotContain(_cache.Name, result);
            using var json = JsonDocument.Parse(result);
            Assert.Equal(start.ProvenanceId, json.RootElement.GetProperty("provenanceId").GetGuid());
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(3, data.GetProperty("assemblies").GetArrayLength());
            Assert.Contains("Super.Extensions", data.GetProperty("drift").GetProperty("added")
                .EnumerateArray().Select(e => e.GetString()));
            Assert.Single(receiver.Records, e => e.Name == Kind + ".drift");
            Assert.All(receiver.Records, e =>
            {
                Assert.Equal(start.ProvenanceId.ToString(), e.Properties[Kind + ".id"]);
                Assert.Equal(job.ToString(), e.Properties[TelemetryConventions.JobKey]);
                Assert.DoesNotContain(_cache.Name, e.Properties["Record"]);
                Assert.Equal(DateTimeKind.Utc, e.EventTime!.Value.Kind);
                Assert.Equal(e.Name, Read(e).GetProperty("type").GetString());
            });
        }
        finally { load.Unload(); }
        return new WeakReference(load);
    }

    [Fact]
    public async Task ReusedHostExtensionsHaveIndependentSessionsAndAThrowingSinkDoesNotStopDelivery()
    {
        var receiver = new Receiver();
        var registration = new JobProvenanceExtension();
        var projects = Enumerable.Range(0, 6).Select(i => Project("job" + i)).ToArray();
        var ids = await Task.WhenAll(projects.Select(path => Task.Run(() =>
        {
            var job = Guid.NewGuid();
            var (snapshot, invoker) = Workflow(receiver, path, job, () => { }, registration, new ThrowingSink());
            invoker.Invoke(TimeSpan.FromSeconds(20));
            using var report = JsonDocument.Parse(snapshot.Value!);
            var identity = report.RootElement.GetProperty("provenanceId").GetGuid();
            Assert.Equal(job, report.RootElement.GetProperty("data").GetProperty("job").GetProperty("jobId").GetGuid());
            return identity;
        })));
        Assert.Distinct(ids);
        Assert.Equal(ids.Order(), receiver.Starts.Select(e => e.ProvenanceId).Order());
        Assert.Equal(ids.Order(), receiver.Records.Where(e => e.Name == Kind)
            .Select(e => Read(e).GetProperty("provenanceId").GetGuid()).Order());
    }

    [Fact]
    public void WithoutAnActiveCollectorTheActivityCannotQueryAnUnrelatedJob()
    {
        Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(new GetJobProvenance()));
        var workflow = new Sequence { Activities = { new SuperInitialize(), new GetJobProvenance() } };
        Assert.Throws<InvalidOperationException>(() => WorkflowInvoker.Invoke(workflow));
    }

    [Fact]
    public void InvalidManifestNeverEchoesInputAndTheOutputCanBeUnbound()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new GetJobProvenance() } };
        var extensions = new IActivityExtension[] { new JobProvenanceExtension() };
        new WorkflowInvoker(root).UseSuperExtensions(root, extensions).Invoke();
        var invalid = new Sequence
        {
            Activities = { new SuperInitialize(), new GetJobProvenance { ExpectedSbom = "private-token.invalid" } }
        };
        var error = Assert.Throws<FormatException>(() =>
            new WorkflowInvoker(invalid).UseSuperExtensions(invalid, extensions).Invoke());
        Assert.DoesNotContain("private-token", error.ToString());
    }

    [Fact]
    public void OversizeEscapedMetadataIsWithheldWithoutTruncatingTheRecord()
    {
        var receiver = new Receiver();
        var root = new Sequence { Activities = { new SuperInitialize() } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [receiver]);
        var robot = Robot(Project("escaped"), Guid.NewGuid());
        ((Job)((Runtime)robot).Information!).ProcessName = new string('漢', 500);
        invoker.Extensions.Add(robot);
        invoker.Invoke();
        var header = Read(Assert.Single(receiver.Records, entry => entry.Name == Kind));
        var job = header.GetProperty("data").GetProperty("job");
        Assert.Equal(JsonValueKind.Null, job.GetProperty("processName").ValueKind);
        Assert.Equal("1.2.3", job.GetProperty("processVersion").GetString());
    }

    [Fact]
    public void FileDigestRefreshesAfterWriteTimeOrSizeChanges()
    {
        string path = Path.Combine(_cache.FullName, "example");
        Assert.Null(AssemblyDigest.ReadFile(path));
        File.WriteAllText(path, "first");
        DateTime time = File.GetLastWriteTimeUtc(path);
        string? first = AssemblyDigest.ReadFile(path);
        Assert.Same(first, AssemblyDigest.ReadFile(path));
        File.WriteAllText(path, "other");
        File.SetLastWriteTimeUtc(path, time.AddMinutes(2));
        Assert.NotEqual(first, AssemblyDigest.ReadFile(path));
        File.WriteAllText(path, "a different size");
        File.SetLastWriteTimeUtc(path, time.AddMinutes(2));
        Assert.Equal(Hash(path).ToUpperInvariant(), AssemblyDigest.ReadFile(path));
    }

    private static JsonElement Read(SinkEvent record)
    {
        using var doc = JsonDocument.Parse(record.Properties["Record"]);
        return doc.RootElement.Clone();
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [Fact]
    public void MeasureStartupThroughFirstStep()
    {
        var projects = new[] { Project("control", enabled: false), Project("enabled") };
        var samples = new[] { new List<double>(), new List<double>() };
        var records = new Receiver();
        long start = 0;
        double elapsed = 0;
        var root = new Sequence
        {
            Activities = { new SuperInitialize(), new Step(() => elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds) }
        };
        WorkflowInspectionServices.CacheMetadata(root);
        for (int pair = -10; pair < 100; pair++)
        {
            for (int order = 0; order < 2; order++)
            {
                int side = (pair + order) & 1;
                var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [records]);
                invoker.Extensions.Add(Robot(projects[side], Guid.NewGuid()));
                records.Records.Clear();
                elapsed = -1;
                start = Stopwatch.GetTimestamp();
                invoker.Invoke();
                Assert.True(elapsed >= 0);
                Assert.Equal(side == 0 ? 0 : 3, records.Records.Count);
                if (pair >= 0) samples[side].Add(elapsed);
            }
        }
        foreach (var side in new[] { 0, 1 })
        {
            var data = samples[side];
            data.Sort();
            var bytes = new FileInfo(Path.Combine(projects[side], "..", "orders.1.2.3.nupkg")).Length;
            output.WriteLine($"Audit={side} bytes={bytes} n={data.Count} median={(data[49] + data[50]) / 2:F3} ms p95={data[94]:F3} ms");
        }
    }

    private string Project(string id, bool enabled = true)
    {
        var folder = _cache.CreateSubdirectory(id + "/orders/1.2.3/content");
        string manifest = enabled ? """{"name":"Orders","dependencies":{"M.Super.Audit.Activities":"[1.0.0]"}}"""
            : """{"name":"Orders","dependencies":{}}""";
        File.WriteAllText(Path.Combine(folder.FullName, "project.json"), manifest);
        using var zip = ZipFile.Open(Path.Combine(folder.Parent!.FullName, "orders.1.2.3.nupkg"), ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        Add("content/project.json", manifest);
        Add("Orders.nuspec", "<package><metadata><id>Orders</id><version>1.2.3</version></metadata></package>");
        return folder.FullName;
    }

    private static (ReadSnapshot Snapshot, WorkflowInvoker Invoker) Workflow(Receiver receiver, string directory,
        Guid jobId, Action action, params IActivityExtension[] extra)
    {
        var output = new Variable<string>("snapshot");
        var snapshot = new ReadSnapshot { Input = output };
        var root = new Sequence
        {
            Variables = { output },
            Activities =
            {
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle }, new SuperInitialize(),
                new Step(action), new GetJobProvenance { ExpectedSbom = EmptyBom, Record = output }, snapshot
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [.. extra, receiver]);
        invoker.Extensions.Add(Robot(directory, jobId));
        return (snapshot, invoker);
    }

    private static IExecutorRuntime Robot(string directory, Guid jobId)
    {
        var job = DispatchProxy.Create<IRunningJobInformation, Job>();
        ((Job)job).Directory = directory;
        ((Job)job).JobId = jobId;
        var runtime = DispatchProxy.Create<IExecutorRuntime, Runtime>();
        ((Runtime)runtime).Information = job;
        return runtime;
    }

    public class Job : DispatchProxy
    {
        internal Guid JobId;
        internal string ProcessName = "Orders";
        internal string? Directory;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_ProjectDirectory" => Directory,
            "get_ProcessVersion" => "1.2.3",
            "get_ProcessName" => ProcessName,
            "get_JobId" => JobId,
            _ => null
        };
    }

    public class Runtime : DispatchProxy
    {
        internal IRunningJobInformation? Information;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "HasFeature" => args?[0] is string key && (key == ExecutorFeatureKeys.RunningJobInformation ||
                key == ExecutorFeatureKeys.RunningJobInformationV7),
            "get_RunningJobInformation" => Information,
            _ => null
        };
    }

    private sealed class ReadSnapshot : CodeActivity
    {
        public InArgument<string> Input { get; set; } = new();
        internal string? Value;
        protected override void Execute(CodeActivityContext context) => Value = Input.Get(context);
    }

    private sealed class Step(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }

    private sealed class Receiver : IRunRecordSink, IWorkflowEventExtension
    {
        public string Name => "ProvenanceReceiver";
        public bool AppliesTo(Activity activity) => false;
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        internal readonly ConcurrentQueue<SinkEvent> Records = new();
        internal readonly ConcurrentQueue<RunContext> Starts = new();
        public void OnRunStarted(WorkflowEvent e) => Starts.Enqueue(e.Run);
        public void EnqueueRecord(SinkEvent record) => Records.Enqueue(record);
    }

    private sealed class ThrowingSink : IRunRecordSink, IActivityExtension
    {
        public string Name => "Broken";
        public bool AppliesTo(Activity activity) => false;
        public void EnqueueRecord(SinkEvent record) => throw new InvalidOperationException();
    }

    public void Dispose() => _cache.Delete(recursive: true);
}
