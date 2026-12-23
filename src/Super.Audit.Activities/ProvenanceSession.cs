using System.Activities;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Super.Extensions;

namespace Super.Audit.Activities;

internal sealed class ProvenanceSession : IProvenanceSession
{
    internal const string Kind = TelemetrySchema.Prefix + "job.provenance";
    internal const string IdField = Kind + ".id";
    private const string SchemaVersion = "1.0.0";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly ExtensionDispatchTrackingParticipant _owner;
    private readonly RunContext _run;
    private readonly AssemblyInventory _inventory;
    private readonly List<LoadedAssembly> _loaded = new();
    private readonly object _header;
    private readonly DateTime _started = DateTime.UtcNow;
    private bool _disposed;

    internal ProvenanceSession(ExtensionDispatchTrackingParticipant owner, RunContext run,
        JobInformation job, string? directory)
    {
        _owner = owner;
        _run = run;
        // File lookup must use the executor's original path, never a masked display
        // string, environment override or workflow argument.
        var package = ProvenancePackage.Read(directory, job.ProcessVersion, job.ProcessKey);
        _header = new
        {
            run.JobId, run.WorkflowInstanceId, run.TraceId, run.IsChildExecutor, run.ResumeSuspended,
            processName = Safe("processName", run.ProcessName),
            processVersion = Safe("processVersion", run.ProcessVersion),
            host = Safe("host", run.MachineName),
            os = Safe("os", RuntimeInformation.OSDescription),
            dotNetVersion = Safe("dotNetVersion", run.DotNetVersion),
            robotVersion = Safe("robotVersion", RobotVersion()),
            workflowVersion = Safe("workflowVersion", run.WorkflowVersion),
            superVersion = Safe("superVersion", run.SuperVersion),
            package = package with
            {
                Id = Safe("packageId", package.Id), Version = Safe("packageVersion", package.Version),
                Sha256 = Digest("sha256", package.Sha256), SignerSha256 = Digest("signerSha256", package.SignerSha256)
            }
        };

        _inventory = new AssemblyInventory(directory, owner.Extensions
            .Select(extension => ExtensionDiscovery.ImplementationType(extension).Assembly).Distinct());
        try
        {
            var initial = _inventory.Drain();
            Publish(Kind, new { job = _header, initialCount = initial.Length, _inventory.Truncated }, _started);
            Append(initial, initialLoad: true);
        }
        catch
        {
            _inventory.Dispose();
            throw;
        }
    }

    // The Robot API assembly version is the SDK version. Only a recognized executor
    // entry assembly provides evidence of the Robot host build.
    private static string? RobotVersion()
    {
        var entry = Assembly.GetEntryAssembly();
        return entry?.GetName().Name is "UiPath.Executor" or "UiRobot" or "UiPath.Robot"
            ? SuperAttacher.InformationalVersion(entry) : null;
    }

    private string? Safe(string field, string? text)
    {
        var policy = _owner.Policy.Redaction;
        if (string.IsNullOrEmpty(text) || policy.IsSensitiveName(field)) return null;
        var safe = policy.Redact(text);
        // Bound each variable string after escaping as well. A dimension
        // truncated halfway through a JSON escape would be unreadable.
        return safe != null && safe.Length <= Math.Min(512, policy.MaxLength) &&
            JsonEncodedText.Encode(safe).EncodedUtf8Bytes.Length <= 512 ? safe : null;
    }

    // These are computed hex values, never supplied text. Respect explicit
    // exclusions without rewriting runs of digits in a file fingerprint.
    private string? Digest(string field, string? value) =>
        _owner.Policy.Redaction.IsSensitiveName(field) ? null : value;

    private object Describe(LoadedAssembly item) => new
    {
        name = Safe("assemblyName", item.Name),
        version = Safe("assemblyVersion", item.Version),
        pkt = Digest("pkt", item.PublicKeyToken),
        sha256 = Digest("sha256", item.Sha256)
    };

    private void Append(LoadedAssembly[] additions, bool initialLoad)
    {
        foreach (var item in additions)
        {
            _loaded.Add(item);
            // Emit one independently parseable record per identity. An entire
            // assembly list can exceed an Application Insights dimension.
            Publish(Kind + ".assembly", new { index = _loaded.Count - 1, initialLoad, assembly = Describe(item) },
                initialLoad ? _started : DateTime.UtcNow);
        }
    }

    public void Drain()
    {
        if (!_disposed) Append(_inventory.Drain(), initialLoad: false);
    }

    private void Publish(string type, object data, DateTime time)
    {
        string record = _owner.Policy.Redaction.PrepareProvenance(Serialize(type, data, time));
        var properties = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IdField] = _run.ProvenanceId.ToString("D"),
            [TelemetryConventions.WorkflowInstanceId] = _run.WorkflowInstanceId.ToString("D"),
            [TelemetryConventions.TraceId] = _run.TraceId,
            ["Record"] = record
        };
        if (_run.JobId is { } job) properties[TelemetryConventions.JobKey] = job.ToString("D");
        _owner.PublishRecord(new SinkEvent(type, properties, time));
    }

    private string Serialize(string type, object data, DateTime time) => JsonSerializer.Serialize(new
    {
        type, schemaVersion = SchemaVersion, _run.ProvenanceId, eventTime = time, data
    }, Json);

    internal static string Snapshot(ActivityContext context, string? expectedSbom)
    {
        if (SuperExtensions.TryDispatcherFor(context)?.Provenance is not ProvenanceSession session || session._disposed)
            throw new InvalidOperationException("Run Super Initialize with the Job Provenance extension enabled first.");
        return session.Snapshot(expectedSbom);
    }

    private string Snapshot(string? expectedSbom)
    {
        Drain();
        ProvenanceDrift? drift = null;
        if (!string.IsNullOrWhiteSpace(expectedSbom))
        {
            var difference = ProvenanceDrift.Compare(expectedSbom, _loaded);
            string[] Names(string[] names) => names.Select(name => Safe("assemblyName", name) ?? "[withheld]").ToArray();
            drift = new(Names(difference.Added), Names(difference.Removed), Names(difference.Changed));
            if (drift.Added.Length + drift.Removed.Length + drift.Changed.Length > 0)
                Publish(Kind + ".drift", new
                {
                    added = drift.Added.Length, removed = drift.Removed.Length, changed = drift.Changed.Length,
                    _inventory.Truncated
                }, DateTime.UtcNow);
        }
        return Serialize(Kind + ".snapshot", new
        {
            job = _header, started = _started, _inventory.Truncated, assemblies = _loaded.Select(Describe), drift
        }, DateTime.UtcNow);
    }

    public void Dispose()
    {
        if (_disposed) return;
        try { Drain(); }
        finally
        {
            _disposed = true;
            _inventory.Dispose();
        }
    }
}
