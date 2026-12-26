using System.Activities;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Json.Activities;
using Xunit;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities.Tests;

internal static class SecurityTestData
{
    internal const string Security = SecurityRecord.Prefix;
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    internal static readonly string Root = Path.Combine(AppContext.BaseDirectory, "siem");
    internal static readonly string Schema = File.ReadAllText(Path.Combine(Root, SecurityRecord.Version + ".schema.json"));
    private static readonly string[] EarlierSchemas =
        [.. new[] { "1.0.0", "1.1.0" }.Select(version => File.ReadAllText(Path.Combine(Root, version + ".schema.json")))];
    internal static readonly string Guide = File.ReadAllText(Path.Combine(Root, "security-events.md")).ReplaceLineEndings("\n");
    internal static readonly string[] Settings = ["Enabled", "File.Directory", "File.MaxFiles", "File.RetentionDays",
        "EventLog.Enabled", "EventLog.AllEvents", "StandardOutput.Enabled", "StandardOutput.AllEvents",
        "Splunk.Url", "Splunk.Token", "Splunk.Index", "Splunk.SourceType", "Splunk.Source", "Splunk.Host", "Splunk.Compress", "Splunk.Acknowledge",
        "Sentinel.Endpoint", "Sentinel.RuleId", "Sentinel.Stream", "Sentinel.TenantId", "Sentinel.ClientId", "Sentinel.ClientSecret",
        "Sentinel.CertificateThumbprint", "Sentinel.MachineStore", "Sentinel.CertificatePath", "Sentinel.CertificatePassword", "Sentinel.TokenFile",
        "Syslog.Address", "Syslog.Format", "Syslog.Framing", "Syslog.Facility", "Syslog.MaxBytes",
        "FlushTimeoutSeconds", "RegisteredSinks", "CaptureInputs", "ActivityMap", "Properties"];
    private static readonly JsonObject Declared = JsonNode.Parse(Schema)!["properties"]!.AsObject();
    private static readonly DateTime Created = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();

    // A test host must never inherit an operator's destination or retention limits.
    [ModuleInitializer]
    internal static void ClearOperatorSettings()
    {
        foreach (var name in Settings)
            Environment.SetEnvironmentVariable(RunConfiguration.Variable(SecuritySettings.Prefix + name), null);
    }

    /// <summary>The JSON examples of docs/security-events.md, in their order.</summary>
    internal static string[] GuideExamples() =>
        [.. Regex.Matches(Guide, "^```json\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline).Select(block => block.Groups[1].Value)];

    internal static JsonElement Validate(string json)
    {
        Assert.Empty(JsonSchemaValidator.Validate(json, Schema));
        // A collector that knows only an earlier version must accept every record.
        Assert.All(EarlierSchemas, schema => Assert.Empty(JsonSchemaValidator.Validate(json, schema)));
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    /// <summary>Check a record of the forwarder. Every test reads its records through this method.</summary>
    internal static JsonElement Produced(string json)
    {
        var record = Validate(json);
        // The schema leaves room for later versions. This producer may write only what its version defines.
        Assert.All(record.EnumerateObject(), field => Assert.True(
            Declared[field.Name] is JsonObject known && known["description"]?.GetValue<string>().StartsWith("Reserved") != true ||
            field.Name.StartsWith(ArgumentPrefix) || field.Name.StartsWith(PropertyPrefix) ||
            field.Name.StartsWith(RunAiUnitsPrefix) || field.Name.StartsWith(RunAiCostPrefix), field.Name));
        Assert.Contains(record.Kind(), Declared[SecurityRecord.Name]!["examples"]!.AsArray().Select(name => name!.GetValue<string>()));
        // Only the audit trail writes these. A copy in a collector would look like a second chain.
        Assert.DoesNotContain(record.EnumerateObject(), field => field.Name.StartsWith(TelemetrySchema.Prefix + "audit."));
        Assert.Equal(SecurityRecord.Version, record.Text(Security + "version"));
        Assert.Equal(TelemetrySchema.Version, record.Text(SchemaVersion));
        // Some collectors look for a timestamp near the start of each line. A fixed width keeps lines sortable.
        Assert.Equal(Security + "time", record.EnumerateObject().First().Name);
        Assert.Matches(@"\A\d{4}(-\d\d){2}T\d\d(:\d\d){2}\.\d{7}Z\z", record.Text(Security + "time"));
        // An event of Orchestrator describes another job or a person. It must not look like an action of this run.
        if (record.Text(SecurityRecord.OrchestratorPrefix + "source") != null)
        {
            Assert.Matches("^(orchestrator|job)\\.", record.Kind());
            Assert.DoesNotContain(record.EnumerateObject(), field => field.Name is WorkflowInstanceId or TraceId || field.Name.Contains(".executor."));
            return record;
        }
        // Other producers can lack a workflow. This one always has a run.
        Assert.True(Guid.TryParse(record.Text(WorkflowInstanceId), out _));
        Assert.True(Guid.TryParseExact(record.Text(TraceId), "N", out _));
        // The executor of a test is this process. Both forms of its creation time keep everything that the system knows.
        Assert.Equal((Environment.ProcessId, Created.ToString("O"), Created.ToFileTimeUtc().ToString()),
            (record.GetProperty(SecurityRecord.ExecutorPid).GetInt32(), record.Text(SecurityRecord.ExecutorCreated), record.Text(SecurityRecord.ExecutorFileTime)));
        return record;
    }

    internal static string? Text(this JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) ? value.GetString() : null;

    internal static string Kind(this JsonElement record) => record.Text(SecurityRecord.Name)!;

    internal static string Outcome(this JsonElement record) => record.Text(Security + "outcome")!;

    internal static string? Step(this JsonElement record) => record.Text(ActivityDisplayName);

    internal static string? Input(this JsonElement record, string name) => record.Text(ArgumentPrefix + name);

    /// <summary>The records of every file, oldest first.</summary>
    internal static JsonElement[] Read(DirectoryInfo folder) =>
        [.. folder.GetFiles("*.jsonl").OrderBy(file => file.Name, StringComparer.Ordinal).SelectMany(file =>
        {
            string text = Read(file);
            Assert.EndsWith("\n", text);
            return text[..^1].Split('\n').Select(Produced);
        })];

    /// <summary>Read like a collector. The run can still have the file open, and Windows then requires this sharing.</summary>
    internal static string Read(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static SecurityEventForwarder Forwarder(Memory destination, bool captureInputs = false, string? map = null) =>
        new(new SecuritySettings
        {
            Enabled = true,
            Destinations = [new(destination.Open)],
            CaptureInputs = captureInputs,
            Map = SecurityActivityMap.Parse(map)
        });

    /// <summary>Run a workflow in this host and return the exception that ended it.</summary>
    internal static Exception? Run(Activity root, IEnumerable<IActivityExtension> extensions,
        Dictionary<string, string>? inputs = null, bool captureArguments = false) =>
        Record.Exception(() => new WorkflowInvoker(root).UseSuperExtensions(root, extensions, captureArguments,
            new RunConfiguration(inputs: inputs, environment: _ => null, machine: () => new Dictionary<string, string>())).Invoke(Limit));
}

/// <summary>A destination that keeps its records in memory.</summary>
internal sealed class Memory : ISink
{
    private readonly ConcurrentQueue<string> _lines = new();
    internal SinkOptions Options { get; init; } = new() { DiagnosticName = "SecurityMemory" };
    internal int Opened;

    internal SinkPipeline Open()
    {
        Interlocked.Increment(ref Opened);
        return new(this, Options);
    }

    internal string Text => string.Join('\n', _lines);
    internal JsonElement[] Records => [.. _lines.Select(SecurityTestData.Produced)];
    internal JsonElement[] Actions => [.. Records.Where(record => !record.Kind().StartsWith("run."))];

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        foreach (var item in batch) _lines.Enqueue(item.Properties["Record"]);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Receives what an ETW session with this provider would receive.</summary>
internal sealed class TraceSession : EventListener
{
    private readonly ConcurrentQueue<EventWrittenEventArgs> _events = new();
    internal EventWrittenEventArgs[] Events => [.. _events];
    internal JsonElement[] Records => [.. _events.Select(item => SecurityTestData.Produced((string)item.Payload![1]!))];

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "M.Super.Siem") EnableEvents(source, EventLevel.Verbose);
    }

    protected override void OnEventWritten(EventWrittenEventArgs item) => _events.Enqueue(item);
}
