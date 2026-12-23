using System.Activities.Tracking;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities;

// One flat record of the docs/telemetry/security schema. Every text is filtered before it is
// added, so the finished JSON can cross the queue without another rewrite.
internal sealed class SecurityRecord
{
    internal const string Version = "1.0.0";
    internal const string Prefix = TelemetrySchema.Prefix + "security.";
    internal const string Name = Prefix + "event";
    private const int MaxValues = 16, MaxValueLength = 256, MaxTextLength = 512, MaxBytes = 64 * 1024;

    private readonly ExtensionDispatchTrackingParticipant _owner;
    private readonly RunContext _run;
    private readonly DateTime _time;
    private readonly JsonObject _fields = new();

    internal SecurityRecord(ExtensionDispatchTrackingParticipant owner, RunContext run, DateTime time, string kind, string outcome)
    {
        (_owner, _run, _time) = (owner, run, time);
        // Keep the time and the routing fields first. Some collectors look for them near the start of a line.
        // A fixed number of decimals also lets the text sort by time.
        _fields[Prefix + "time"] = time.ToString("O", CultureInfo.InvariantCulture);
        _fields[Prefix + "id"] = Guid.NewGuid();
        _fields[Name] = kind;
        _fields[Prefix + "category_uid"] = Category(kind);
        _fields[Prefix + "outcome"] = outcome;
        _fields[Prefix + "version"] = Version;
        _fields[SchemaVersion] = TelemetrySchema.Version;
        _fields[WorkflowInstanceId] = run.WorkflowInstanceId;
        _fields[TraceId] = run.TraceId;
        if (run.JobId is { } job) _fields[JobKey] = job;
        Text(ServiceName, run.ProcessName);
        Text(ServiceVersion, run.ProcessVersion);
        Text(HostName, run.MachineName);
        Text("user.name", run.UserName);
        Text(RobotName, run.RobotName);
        Text(FolderName, run.FolderName);
        Text(TenantName, run.TenantName);
        Text(OrganizationId, run.OrganizationId);
    }

    // The closest OCSF category. Zero means that OCSF has no class for this event.
    private static int Category(string kind) => kind switch
    {
        "file.write" or "file.move" or "file.delete" or "process.start" or
            "code.invoke" or "powershell.invoke" or "python.invoke" => 1,
        "credential.read" or "asset.read" or "secret.read" => 3,
        "http.request" or "mail.send" => 4,
        "run.started" or "run.completed" or "run.faulted" or
            "database.execute" or "ai.invoke" or "mcp.invoke" => 6,
        _ => 0
    };

    private ValueRedaction Policy => _owner.Policy.Redaction;

    /// <summary>The spelling of a label, or of the last part of a field name. Log stores read a dot as nesting.</summary>
    internal static bool ValidName(string? name) => name != null && Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z");

    internal void Activity(ActivityInfo info, string clrType, TimeSpan? duration)
    {
        Text(ActivityId, info.Id);
        Text(ActivityInstanceId, info.InstanceId);
        Text(ActivityDisplayName, info.Name);
        Text(ActivityClrType, clrType);
        if (duration is { } elapsed) _fields[ActivityDurationMs] = elapsed.TotalMilliseconds;
    }

    internal void Failure(string? type) => Text(ExceptionType, type);

    // Output capture may be on for another extension, so check the direction of each argument again.
    // A secret read may say which asset it used and nothing else. Any other step needs a rule that lists the name.
    internal void Inputs(ExtensionExecutionContext context, bool secretRead)
    {
        int count = 0;
        foreach (var (name, value) in context.Arguments)
        {
            bool selected = secretRead ? name is "AssetName" or "FolderPath" or "OrchestratorFolderPath"
                : context.Settings.AllowsArgument(name, requireList: true) && ValidName(name);
            if (count == MaxValues || !selected || !context.IsInput(_owner.Policy, name) || Policy.ExcludeName(name) ||
                value is not string { Length: > 0 and <= MaxValueLength } text || Discloses(text)) continue;
            _fields[ArgumentPrefix + name] = text;
            count++;
        }
    }

    /// <summary>Add a workflow's own label and its allowed scalar values. Returns false for an unusable label.</summary>
    internal bool Business(string? label, Dictionary<string, object>? properties, IReadOnlySet<string> allowed)
    {
        if (!ValidName(label) || !Text(Prefix + "label", label)) return false;
        if (properties is not { Count: > 0 and <= 256 } || allowed.Count == 0) return true;
        // Judge the whole set. An entry that is not allowed can still name what Value holds.
        var all = properties.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value)).ToArray();
        bool hideValue = Policy.PairWithholdsValue(all);
        // Never call ToString on a workflow object or read its members.
        var selected = all.Where(item => allowed.Contains(item.Key) &&
            !(hideValue && item.Key.Equals("Value", StringComparison.OrdinalIgnoreCase)) &&
            !(item.Value is string text && Discloses(text)) &&
            item.Value is string or bool or char or byte or sbyte or short or ushort or int or uint
                or long or ulong or float or double or decimal or DateTime or DateTimeOffset or Guid or TimeSpan);
        foreach (var (name, value) in Policy.WriteProperties(selected, Policy.Format))
            if (value.Length <= MaxValueLength && !Discloses(value)) _fields[PropertyPrefix + name] = value;
        return true;
    }

    /// <summary>The finished event, or null if the run's policy withholds records or this one is too large.</summary>
    internal SinkEvent? Build()
    {
        if (Policy.ExcludeName("Record") || Policy.RedactEventName(Name) != Name) return null;
        string json = _fields.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) return null;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Record"] = Policy.PrepareRecord(json),
            [WorkflowInstanceId] = _run.WorkflowInstanceId.ToString("D"),
            [TraceId] = _run.TraceId
        };
        if (_run.JobId is { } job) fields[JobKey] = job.ToString("D");
        return new(Name, fields, _time);
    }

    private bool Text(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || Policy.IsSensitiveName(key) || Discloses(value) ||
            Policy.Redact(value) is not { Length: > 0 and <= MaxTextLength } text) return false;
        _fields[key] = text;
        return true;
    }

    // Whether the text repeats a credential or asset value that this run's settings resolved.
    private bool Discloses(string text) => _owner.Configuration is { } settings && settings.Scrub(text) != text;
}
