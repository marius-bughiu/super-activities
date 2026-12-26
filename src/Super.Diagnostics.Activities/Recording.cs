using System.Activities.Tracking;
using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>A versioned, filtered copy of a workflow's recent activity transitions.</summary>
public sealed class FlightSnapshot
{
    internal FlightSnapshot(string json, int count, long dropped)
    {
        Json = json;
        Count = count;
        Dropped = dropped;
    }

    /// <summary>A compact JSON document. Treat retained names and opt-in argument text as sensitive.</summary>
    public string Json { get; }
    /// <summary>Number of transitions present in <see cref="Json"/>.</summary>
    public int Count { get; }
    /// <summary>
    /// Transitions lost to recording limits or discarded after resolving a new credential. With a test profile also
    /// those that a capture level hid or that came before the recorder was ready.
    /// </summary>
    public long Dropped { get; }
}

// Store only filtered JSON, never Activity objects, exception instances, raw
// argument dictionaries or the mutable workflow execution context.
internal sealed class Recording(RecorderSettings settings)
{
    internal const string Kind = TelemetrySchema.Prefix + "diagnostics.flight";
    private const int Envelope = 512;
    private readonly object _gate = new();
    private TransitionRing _ring = new(settings.Count, settings.Bytes - Envelope);
    private string? _lastFault;
    private bool _failed;
    private bool _released;
    private bool _sawStart;
    private bool _shortened;
    private int _sensitiveValueCount;

    // Never attempt to match newly learned credentials against clipped strings. Check the
    // others before any further append, read or publish. A transition whose names are whole
    // and repeat none stays, because the steps before a failure often read a credential.
    private void CheckCredentials()
    {
        int current = RuntimeScope.Dispatcher?.Configuration?.SensitiveValueCount ?? 0;
        if (_sensitiveValueCount == current) return;
        var bytes = new ArrayBufferWriter<byte>(_ring.BytesUsed + Envelope);
        using (var json = new Utf8JsonWriter(bytes)) _ring.WriteTo(json);
        _ring.DiscardHistory();
        bool kept = false;
        foreach (var item in JsonNode.Parse(bytes.WrittenSpan)!.AsArray())
        {
            bool reduced = (bool)item!["reduced"]!;
            kept = !(reduced && _shortened) && IsSafe(item["displayName"]) && IsSafe(item["activityType"]) &&
                IsSafe(item["workflowFile"]) && IsSafe(item["idRef"]);
            if (!kept) continue;
            if (reduced || !item["arguments"]!.AsObject().All(argument => IsSafe(argument.Key) && IsSafe(argument.Value)))
            {
                item["arguments"] = new JsonObject();
                item["reduced"] = true;
            }
            _ring.Restore(Encoding.UTF8.GetBytes(item.ToJsonString()));
        }
        if (!kept) _lastFault = null;
        _sensitiveValueCount = current;

        static bool IsSafe(JsonNode? text) => (string?)text is var value && Safe(value, int.MaxValue) == value;
    }

    // Another extension can keep the public RunContext after completion.
    // Keep only an empty, closed recording to reject duplicate fault signals.
    internal void Release()
    {
        lock (_gate)
        {
            if (_released) return;
            _released = true;
            _failed = true;
            _lastFault = null;
            _ring.Clear();
            _ring = new TransitionRing(0, 0);
        }
    }

    internal void Observe(ExtensionExecutionContext context)
    {
        // A late attachment, a reload and a new binding all start an empty recording in the middle of a run.
        // The root of a host that tracks only a part of the workflow says nothing about the steps outside.
        if (context.IsRoot && context.State == ActivityStates.Executing && RuntimeScope.Dispatcher?.SeesWholeWorkflow == true)
            lock (_gate) _sawStart = true;
        if (!context.Settings.ShouldEmit(context.State))
        {
            if (settings.WholeRun) lock (_gate) if (!_failed) _ring.Skip();
            return;
        }
        var arguments = settings.Arguments ? context.Arguments : null;
        lock (_gate)
        {
            if (_failed) return;
            CheckCredentials();
            Add(context.Run, context.Activity, context.RecordNumber, context.EventTime, context.State,
                context.Duration, context.DesignId, arguments, context.Redaction);
        }
    }

    // Some hosts signal an unhandled source without ever closing its activity.
    // If outer cleanup was observed, end the report with the actual fault source.
    internal FlightSnapshot? Failure(RunContext run, ActivityFaultEvent? failure)
    {
        lock (_gate)
        {
            if (_failed) return null;
            CheckCredentials();
            _failed = true;
            if (failure != null && _lastFault != failure.FaultSource.InstanceId &&
                RuntimeScope.Dispatcher is { } owner &&
                owner.FaultDefinition(failure.FaultSource.Id) is { } source)
            {
                Add(run, failure.FaultSource, failure.RecordNumber, failure.DecisionTime,
                    ActivityStates.Faulted, null, ActivityIdentity.IdRef(source), null, owner.Policy.Redaction);
            }
            return Snapshot(run, failure == null ? "faulted" : "unhandled");
        }
    }

    private void Add(RunContext run, ActivityInfo activity, long number, DateTime time, string state,
        TimeSpan? duration, string? idRef, IReadOnlyDictionary<string, object?>? arguments, ValueRedaction policy)
    {
        // The dispatcher filters display names and the run's workflow file.
        // Filter the remaining metadata before any clipping or retry.
        string typeName = policy.Redact(activity.TypeName) ?? ValueRedaction.RedactedValue;
        if (idRef != null && policy.Redact(idRef) != idRef) idRef = null;
        var buffer = new ArrayBufferWriter<byte>(512);
        Serialize(details: true);
        if (buffer.WrittenCount + sizeof(int) > settings.Bytes - Envelope)
        {
            // Even a very large argument or display name must leave a usable identity.
            buffer.Clear();
            Serialize(details: false);
        }
        if (_ring.Append(buffer.WrittenSpan))
            _lastFault = state == ActivityStates.Faulted ? activity.InstanceId : null;

        void Serialize(bool details)
        {
            int maxName = details ? 256 : 64, maxId = details ? 128 : 64;
            // A test finds an activity by one of these. A cut name can also be the whole name of another activity.
            string? type = Safe(typeName, maxName);
            _shortened |= activity.Name.Length > maxName || idRef?.Length > maxId ||
                typeName.Length > maxName && ActivityIdentity.ShortName(type ?? "") != ActivityIdentity.ShortName(typeName);
            using var writer = new Utf8JsonWriter(buffer);
            writer.WriteStartObject();
            writer.WriteNumber("recordNumber", number);
            writer.WriteString("eventTime", time);
            writer.WriteString("state", state);
            writer.WriteString("instanceId", activity.InstanceId);
            writer.WriteString("definitionId", activity.Id);
            writer.WriteString("displayName", Safe(activity.Name, maxName));
            writer.WriteString("activityType", type);
            string? file = run.WorkflowFileUnchanged ? FileName(run.WorkflowFilePath) : null;
            writer.WriteString("workflowFile", Safe(file, maxName) == file ? file : null);
            writer.WriteString("idRef", Safe(idRef, maxId) == idRef ? idRef : null);
            if (duration.HasValue) writer.WriteNumber("durationMs", duration.Value.TotalMilliseconds);
            else writer.WriteNull("durationMs");
            bool reduced = !details || activity.Name.Length > 256 || typeName.Length > 256 ||
                file?.Length > 256 || idRef?.Length > 128;
            writer.WriteStartObject("arguments");
            if (details && arguments != null)
            {
                int count = 0;
                foreach (var (name, value) in arguments)
                {
                    // CapturePolicy supplies redacted text only. Never convert an
                    // unknown object or call its ToString from a tracking callback.
                    if (value is not string text || name.Length > 128 || count >= 32)
                    {
                        reduced = true;
                        continue;
                    }
                    if (text.Length > 512 || ValueRedaction.OriginalLength(text) != null) reduced = true;
                    writer.WriteString(name, Safe(text, 512));
                    count++;
                }
            }
            writer.WriteEndObject();
            writer.WriteBoolean("reduced", reduced);
            writer.WriteEndObject();
        }
    }

    private static string? FileName(string? path)
    {
        if (path == null) return null;
        return path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
    }

    private static string? Safe(string? text, int limit)
    {
        if (text == null) return null;
        if (RuntimeScope.Settings is RunConfiguration run) text = run.Scrub(text);
        if (text.Length <= limit) return text;
        return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
    }

    internal FlightSnapshot Snapshot(RunContext run, string reason)
    {
        lock (_gate)
        {
            CheckCredentials();
            long dropped = _ring.Dropped + (settings.WholeRun ? RuntimeScope.Dispatcher?.LostStates ?? 0 : 0);
            var bytes = new ArrayBufferWriter<byte>(_ring.BytesUsed + Envelope);
            using (var json = new Utf8JsonWriter(bytes))
            {
                json.WriteStartObject();
                json.WriteString("type", Kind);
                json.WriteString("schemaVersion", "1.0.0");
                json.WriteString("reason", reason);
                json.WriteString("workflowInstanceId", run.WorkflowInstanceId);
                if (run.JobId.HasValue) json.WriteString("jobId", run.JobId.Value);
                else json.WriteNull("jobId");
                json.WriteString("traceId", run.TraceId);
                json.WriteNumber("count", _ring.Count);
                json.WriteNumber("dropped", dropped);
                // Only a whole-run recorder counts what it did not see, so only it can say that nothing is missing.
                json.WriteBoolean("complete", settings.WholeRun && _sawStart && !_shortened && dropped == 0);
                json.WritePropertyName("transitions");
                _ring.WriteTo(json);
                json.WriteEndObject();
            }
            return new(Encoding.UTF8.GetString(bytes.WrittenSpan), _ring.Count, dropped);
        }
    }
}
