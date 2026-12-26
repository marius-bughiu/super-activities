using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Super.Cli.Trail;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Json.Activities;
using Super.Shared;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Audit.Activities.Tests;

#pragma warning disable SUPEREXP001 // Supply assets as a Robot host can.
/// <summary>One robot machine: a spool, a key and what each store received.</summary>
internal sealed class TrailJob : IDisposable
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private static readonly string[] Schemas = [.. new[] { "1.0.0", "1.1.0", "1.2.0" }.Select(version =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "security", version + ".schema.json")))];
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly DirectoryInfo _root = TrailJob.TemporaryFolder();

    /// <summary>The temporary folder of macOS lies behind a link, which private files refuse.</summary>
    internal static DirectoryInfo TemporaryFolder()
    {
        string path = Directory.CreateTempSubdirectory("Super Audit ").FullName;
        return new(OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + path : path);
    }

    internal TrailJob()
    {
        Signer = new(_key);
        Directory.CreateDirectory(Project);
        File.WriteAllText(Path.Combine(Project, "project.json"), """{"dependencies":{"M.Super.Audit.Activities":"[1.0.0]","M.Super.Siem.Activities":"[1.0.0]"}}""");
        SuperExtensions.Clear();
        (Id, Runtime) = (Guid.Empty, null!);
        For(Guid.NewGuid());
    }

    internal TestSigner Signer { get; }
    internal TestStore Store { get; } = new();
    internal IExecutorRuntime Runtime { get; private set; }
    internal Guid Id { get; private set; }
    internal string Folder => Path.Combine(_root.FullName, "spool");
    internal FileInfo[] Spool => new DirectoryInfo(Folder) is { Exists: true } folder ? folder.GetFiles("*.jsonl") : [];
    internal string Pem => _key.ExportSubjectPublicKeyInfoPem();
    internal List<string> Messages => ((RecordingExecutorRuntime)Runtime).Messages;

    internal TrailJob For(Guid job)
    {
        (Id, Runtime) = (job, Robot(job));
        return this;
    }

    private IExecutorRuntime Robot(Guid job)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var information = DispatchProxy.Create<IRunningJobInformation, WorkflowProvenanceTests.Job>();
        ((WorkflowProvenanceTests.Job)information).JobId = job;
        ((WorkflowProvenanceTests.Job)information).Directory = Project;
        ((RecordingExecutorRuntime)runtime).JobInformation = information;
        ((RecordingExecutorRuntime)runtime).Settings = new Reader(ProjectSettings);
        return runtime;
    }

    private string Project => Path.Combine(_root.FullName, "project");
    internal Dictionary<string, string> ProjectSettings { get; } = [];

    internal string Evidence => Path.Combine(Folder, "evidence");
    internal FileInfo[] Waiting => new DirectoryInfo(Evidence) is { Exists: true } folder ? folder.GetFiles() : [];

    internal AuditTrailSettings Settings(int records = 200, double seconds = 60, double flush = 10, long megabytes = 16, bool inputs = false,
        string? map = null, TimestampClient? timestamps = null, long? segments = null, params IAuditStore[] stores) => new()
    {
        Evidence = new(Evidence, megabytes * 1024 * 1024, Limit, stores.Length > 0 ? stores : [Store]),
        Enabled = true, Spool = new(PrivateFiles.Audit, Folder, segments ?? megabytes * 1024 * 1024), CheckpointRecords = records,
        CheckpointAge = TimeSpan.FromSeconds(seconds), Flush = TimeSpan.FromSeconds(flush), Signer = Signer, CaptureInputs = inputs,
        Map = SecurityActivityMap.Parse(map), Timestamps = timestamps, Stores = stores.Length > 0 ? stores : [Store]
    };

    /// <summary>Run as the Robot does. Super Initialize finds the trail through the project's dependency.</summary>
    internal Exception? Run(Activity root, AuditTrailSettings? settings = null)
    {
        AuditTrailSettings.Source = _ => settings ?? Settings();
        var invoker = new WorkflowInvoker(Initialized(root));
        invoker.Extensions.Add(Runtime);
        return Record.Exception(() => invoker.Invoke(Limit));
    }

    internal static Activity Initialized(Activity root) => new Sequence
    {
        Activities = { new SuperInitialize { AdditionalEvents = WorkflowEvents.Lifecycle | WorkflowEvents.Faults }, root }
    };

    /// <summary>Check the stored segments as an auditor does.</summary>
    internal ChainVerifier Verify(Action<List<string>>? change = null)
    {
        var folder = _root.CreateSubdirectory("audit-" + Guid.NewGuid().ToString("N"));
        var lines = Store.Lines.ToList();
        change?.Invoke(lines);
        File.WriteAllText(Path.Combine(folder.FullName, "chain.jsonl"), string.Concat(lines.Select(line => line + "\n")));
        return VerifyFolder(folder.FullName);
    }

    internal ChainVerifier VerifyFolder(string folder)
    {
        var verifier = new ChainVerifier([new TrustedKey(Pem)], []);
        verifier.Verify(ChainFiles.Find(folder).SelectMany(file => ChainFiles.Read(file, default)));
        return verifier;
    }

    /// <summary>The records that reached the store. Each one must be valid for every published 1.x schema.</summary>
    internal JsonElement[] Records => [.. Store.Lines.Where(line => !line.Contains("audit.signature.")).Select(line =>
    {
        Assert.All(Schemas, schema => Assert.Empty(JsonSchemaValidator.Validate(line, schema)));
        var record = JsonSerializer.Deserialize<JsonElement>(line);
        Assert.All(record.EnumerateObject(), item => Assert.True(Known.Contains(item.Name) || item.Name.Contains("activity.argument.") || item.Name.Contains(".property.")
            || item.Name.StartsWith(TelemetryConventions.RunAiCostPrefix), item.Name));
        return record;
    })];

    private static readonly HashSet<string> Known = [.. JsonDocument.Parse(Schemas[^1]).RootElement.GetProperty("properties").EnumerateObject().Select(field => field.Name)];

    /// <summary>The events without the provenance, whose number depends on the loaded assemblies.</summary>
    internal string[] Kinds => [.. Records.Select(record => record.Kind()).Where(kind => kind != AuditChain.Package)];

    // An asset has the name of its value here.
    private sealed class Reader(Dictionary<string, string> values) : IActivitiesSettingsReader, IConfigurationAssetProvider
    {
        public string? GetValue(string name) => values.GetValueOrDefault("asset:" + name);

        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }

    public void Dispose()
    {
        AuditTrailSettings.Source = AuditTrailSettings.Read;
        SuperExtensions.Clear();
        _key.Dispose();
        // A worker that a test left waiting can still close a file.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _root.Delete(recursive: true);
                return;
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(100); }
        }
    }
}

internal static class TrailRecords
{
    internal static string Kind(this JsonElement record) => record.Text(AuditChain.Name)!;
    internal static string? Text(this JsonElement record, string name) => record.TryGetProperty(name, out var value) ? value.ToString() : null;
}

internal sealed class TestSigner(ECDsa key) : IDigestSigner
{
    /// <summary>Runs before each signature. Throw or wait to act as a service that does not answer.</summary>
    internal Func<CancellationToken, Task>? Before { get; set; }
    public string KeyId => "test-key/1";
    public SignatureAlgorithm Algorithm => SignatureAlgorithm.ES256;

    public async Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellation)
    {
        if (Before is { } before) await before(cancellation);
        return key.SignHash(digest);
    }
}

internal sealed class TestStore : IAuditStore
{
    private readonly List<SealedSegment> _segments = [];
    public string Address { get; } = Guid.NewGuid().ToString();
    internal Func<CancellationToken, Task>? Before { get; set; }
    /// <summary>Chooses segments that do not arrive.</summary>
    internal Func<SealedSegment, bool>? Refuse { get; set; }

    internal SealedSegment[] Segments
    {
        get { lock (_segments) return [.. _segments]; }
    }

    internal string[] Lines => [.. Segments.OrderBy(segment => segment.Chain).ThenBy(segment => segment.Checkpoint)
        .SelectMany(segment => Encoding.UTF8.GetString(segment.Content).Split('\n', StringSplitOptions.RemoveEmptyEntries))];

    public async Task SaveAsync(SealedSegment segment, CancellationToken cancellation)
    {
        if (Before is { } before) await before(cancellation);
        if (Refuse?.Invoke(segment) == true) throw new HttpRequestException();
        lock (_segments) _segments.Add(segment);
    }

    internal Func<EvidenceFile, bool>? RefuseFile { get; set; }
    internal Dictionary<string, byte[]> Files { get; } = [];
    internal int Attempts;

    public async Task SaveFileAsync(EvidenceFile file, CancellationToken cancellation)
    {
        Interlocked.Increment(ref Attempts);
        if (Before is { } before) await before(cancellation);
        if (RefuseFile?.Invoke(file) == true) throw new HttpRequestException();
        using var copy = new MemoryStream();
        file.Content.Position = 0;
        await file.Content.CopyToAsync(copy, cancellation);
        lock (Files) Files.TryAdd(file.Name, copy.ToArray());
    }
}
