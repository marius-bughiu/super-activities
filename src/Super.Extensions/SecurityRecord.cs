using System.Activities.Tracking;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Shared;
using static Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

// One flat record of the docs/telemetry/security schema. The security event forwarder of the Siem
// package and the AI records share it. Every text is filtered before it is added, so the finished
// JSON can cross the queue without another rewrite.
internal sealed partial class SecurityRecord
{
    internal const string Version = "1.2.0";
    internal const string Prefix = TelemetrySchema.Prefix + "security.";
    internal const string Name = SecurityEnvelope.Event;
    internal const string Outcome = SecurityEnvelope.Outcome;
    internal const string Label = Prefix + "label";
    internal const string OmittedFields = Prefix + "omitted_fields";
    internal const string UserName = "user.name";
    private const string Executor = TelemetrySchema.Prefix + "executor.";
    internal const string ExecutorPid = Executor + "pid";
    internal const string ExecutorCreated = Executor + "creation_time";
    internal const string ExecutorFileTime = Executor + "creation_filetime";
    private const int MaxValues = 16, MaxValueLength = 256, MaxTextLength = 512, MaxBytes = 64 * 1024;

    // The system reuses process IDs. Together with the creation time an ID stays unique on one machine.
    private static readonly DateTime? ProcessCreated = ReadProcessCreated();

    // Both are null for a record that describes something outside this workflow.
    private readonly ExtensionDispatchTrackingParticipant? _owner;
    private readonly RunContext? _run;
    private readonly ValueRedaction? _policy;
    private readonly RunConfiguration? _settings;
    private readonly DateTime _time;
    private readonly JsonObject _fields;

    internal string Kind { get; }

    /// <summary>Whether ETW has this record. It confirms nothing, so a second attempt must not write it again.</summary>
    internal bool Traced { get; set; }

    internal SecurityRecord(ExtensionDispatchTrackingParticipant owner, RunContext run, DateTime time, string kind, string outcome)
    {
        (_owner, _run, _time, Kind) = (owner, run, time, kind);
        _fields = SecurityEnvelope.Create(time, kind, Category(kind), outcome, Version);
        Stamp(run.Policy);
        _fields[WorkflowInstanceId] = run.WorkflowInstanceId;
        _fields[TraceId] = run.TraceId;
        if (run.JobId is { } job) _fields[JobKey] = job;
        Text(ServiceName, run.ProcessName);
        Text(ServiceVersion, run.ProcessVersion);
        Text(HostName, run.MachineName);
        Text(UserName, run.UserName);
        _fields[ExecutorPid] = Environment.ProcessId;
        if (ProcessCreated is { } created)
        {
            _fields[ExecutorCreated] = created.ToString("O", CultureInfo.InvariantCulture);
            // Text, because many JSON readers round integers above 2^53.
            _fields[ExecutorFileTime] = created.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture);
        }
        Text(RobotName, run.RobotName);
        Text(FolderName, run.FolderName);
        Text(TenantName, run.TenantName);
        AddId(OrganizationId, run.OrganizationId);
    }

    /// <summary>
    /// A record of another system. The given policy filters it, and it names neither this workflow nor its executor.
    /// Every copy of one event has the same ID, so that a receiver can remove duplicates.
    /// </summary>
    internal SecurityRecord(ValueRedaction policy, RunConfiguration? settings, DateTime time, string kind, string outcome, Guid id)
    {
        (_policy, _settings, _time, Kind) = (policy, settings, time, kind);
        _fields = SecurityEnvelope.Create(time, kind, Category(kind), outcome, Version);
        _fields[Prefix + "id"] = id;
    }

    private static DateTime? ReadProcessCreated()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }

    // The closest OCSF category. Zero means that OCSF has no class for this event.
    private static int Category(string kind) => kind switch
    {
        "file.write" or "file.move" or "file.delete" or "process.start" or
            "code.invoke" or "powershell.invoke" or "python.invoke" => 1,
        "credential.read" or "asset.read" or "secret.read" or TenantAuditKind or OrganizationAuditKind => 3,
        "http.request" or "mail.send" => 4,
        "run.started" or "run.completed" or "run.faulted" or
            "database.execute" or "ai.invoke" or "mcp.invoke" or AiCallKind or AiBudgetKind or AiUsageKind or ActivityFault or
            JobCreatedKind or JobStartedKind or JobCompletedKind or JobFaultedKind or JobStoppedKind => 6,
        _ => 0
    };

    private ValueRedaction Policy => _policy ?? _owner!.Policy.Redaction;
    private RunConfiguration? Settings => _owner == null ? _settings : _owner.Configuration;

    /// <summary>The spelling of a label, or of the last part of a field name. Log stores read a dot as nesting.</summary>
    internal static bool ValidName([NotNullWhen(true)] string? name) => name != null && Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z");

    internal void Activity(ActivityInfo info, string clrType, TimeSpan? duration, bool named = true)
    {
        Text(ActivityId, info.Id);
        Text(ActivityInstanceId, info.InstanceId);
        if (named) Text(ActivityDisplayName, info.Name);
        Text(ActivityClrType, clrType);
        if (duration is { } elapsed) _fields[ActivityDurationMs] = elapsed.TotalMilliseconds;
    }

    internal void Failure(string? type) => Text(ExceptionType, type);

    // Output capture may be on for another extension, so check the direction of each argument again.
    // A secret read may say which asset it used and nothing else. Any other step needs a rule that lists the name.
    // The audit trail keeps a keyed fingerprint of the other inputs, so that two records can be compared.
    internal void Inputs(ExtensionExecutionContext context, bool secretRead, bool fingerprints = false)
    {
        int count = 0;
        foreach (var (name, value) in context.Arguments)
        {
            bool selected = secretRead ? name is "AssetName" or "FolderPath" or "OrchestratorFolderPath"
                : context.Settings.AllowsArgument(name, requireList: true) && ValidName(name);
            if (count == MaxValues || !context.IsInput(_owner!.Policy, name) || Policy.ExcludeName(name) ||
                value is not string { Length: > 0 } plain || Discloses(plain)) continue;
            string? text = selected ? plain : fingerprints && !secretRead && ValidName(name) ? (context.Arguments as FingerprintedArguments)?.Hash(name) : null;
            if (text is not { Length: <= MaxValueLength }) continue;
            _fields[ArgumentPrefix + name] = text;
            count++;
        }
    }

    /// <summary>Add a workflow's own label and its allowed scalar values. Returns false if the label must stay out.</summary>
    internal bool Business(string label, Dictionary<string, object?> properties, IReadOnlySet<string> allowed)
    {
        using var scope = PolicyScope();
        // A partly masked label would no longer name the event.
        if (!Allows(label)) return false;
        _fields[Label] = label;
        if (properties.Count is 0 or > 256 || allowed.Count == 0) return true;
        // Judge the whole set. An entry that is not allowed can still name what Value holds.
        bool hideValue = Policy.PairWithholdsValue(properties);
        // Never call ToString on a workflow object or read its members.
        var selected = properties.Where(item => allowed.Contains(item.Key) &&
            !(hideValue && item.Key.Equals("Value", StringComparison.OrdinalIgnoreCase)) &&
            !(item.Value is string text && Discloses(text)) &&
            item.Value is string or bool or char or byte or sbyte or short or ushort or int or uint
                or long or ulong or float or double or decimal or DateTime or DateTimeOffset or Guid or TimeSpan);
        foreach (var (name, value) in Policy.WriteProperties(selected, Policy.Format))
            if (value.Length <= MaxValueLength && !Discloses(value)) _fields[PropertyPrefix + name] = value;
        return true;
    }

    /// <summary>Whether a workflow's own text can leave the job unchanged.</summary>
    internal bool Allows(string text)
    {
        using var scope = PolicyScope();
        return !Discloses(text) && Policy.Redact(text) == text;
    }

    /// <summary>The finished event, or null if it is too large.</summary>
    internal SinkEvent? Build()
    {
        string json = _fields.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) return null;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Record"] = Policy.PrepareRecord(json)
        };
        if (_run != null) (fields[WorkflowInstanceId], fields[TraceId]) = (_run.WorkflowInstanceId.ToString("D"), _run.TraceId);
        if (_run?.JobId is { } job) fields[JobKey] = job.ToString("D");
        return new(Name, fields, _time);
    }

    // The schema names these fields, so the project's list of sensitive names does not apply to them.
    private void Text(string key, string? value)
    {
        if (Filter(value) is { Length: <= MaxTextLength } text) _fields[key] = text;
    }

    /// <summary>
    /// Add an ID that another system created. Random digits of a GUID can pass the check for card numbers, and a masked ID
    /// would name nothing. Anything else is filtered like every text.
    /// </summary>
    internal void AddId(string key, string? value)
    {
        if (!ValueRedaction.IsId(value)) Text(key, value);
        else if (!Discloses(value)) _fields[key] = value;
    }

    private string? Filter(string? value)
    {
        using var scope = PolicyScope();
        return !string.IsNullOrWhiteSpace(value) && !Discloses(value) && Policy.Redact(value) is { Length: > 0 } text ? text : null;
    }

    // While failure snapshots are on, the policy hides every text that repeats a setting from an asset. Even a
    // value such as "1" counts. That rule needs a dispatcher and protects exception texts, which no record holds.
    private RuntimeScope PolicyScope() => new(Settings?.Runtime, Settings);

    // Whether the text repeats a credential that this run's settings resolved.
    private bool Discloses(string text) => Settings is { } settings && settings.Scrub(text, credentialsOnly: true) != text;
}
