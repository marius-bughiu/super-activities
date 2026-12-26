using System.Text.Json.Nodes;

namespace Super.Extensions;

// Audit entries and job events that the Siem package reads from Orchestrator. docs/telemetry/security/1.2.0.md
// describes every field.
internal sealed partial class SecurityRecord
{
    internal const string TenantAuditKind = "orchestrator.audit", OrganizationAuditKind = "orchestrator.organization_audit",
        JobCreatedKind = "job.created", JobStartedKind = "job.started", JobCompletedKind = "job.completed",
        JobFaultedKind = "job.faulted", JobStoppedKind = "job.stopped";
    internal const string OrchestratorPrefix = TelemetrySchema.Prefix + "orchestrator.";
    // The largest text that every 1.x schema accepts.
    private const int MaxRawLength = 4096;

    /// <summary>Add one text of the source system. A longer text than the schema allows is left out.</summary>
    internal void Add(string key, string? value) => Text(key, value);

    /// <summary>
    /// Add who acted. An audit entry exists to name that person, and many user names are email addresses, which the
    /// detectors mask by default. Only a credential of this run stays out.
    /// </summary>
    internal void AddIdentity(string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Length <= MaxTextLength && !Discloses(value)) _fields[key] = value;
    }

    /// <summary>Add a text for people. A long one loses its end after it was filtered, so that no part of a secret can slip through.</summary>
    internal void AddMessage(string key, string? value)
    {
        if (Filter(value) is { } text) _fields[key] = text.Length <= MaxTextLength ? text : text[..Whole(text, MaxTextLength - Cut.Length)] + Cut;
    }

    /// <summary>Add the filtered source record, or say that it is too long or was withheld.</summary>
    internal void AddRaw(JsonNode source)
    {
        RemoveArguments(source, 0);
        if (Filter(source.ToJsonString()) is { Length: <= MaxRawLength } text) _fields[OrchestratorPrefix + "raw"] = text;
        else _fields[OrchestratorPrefix + "raw_omitted"] = true;
    }

    // Orchestrator writes some objects as JSON inside a text. The redaction policy knows sensitive names, but the
    // arguments of a job stay out whatever they are called.
    private static JsonNode? RemoveArguments(JsonNode? node, int depth)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var (name, value) in item.ToArray())
                    if (name.EndsWith("Arguments", StringComparison.OrdinalIgnoreCase) || depth > 16) item.Remove(name);
                    else if (RemoveArguments(value, depth + 1) is { } changed) item[name] = changed;
                break;
            case JsonArray list:
                for (int i = 0; i < list.Count; i++)
                    if (RemoveArguments(list[i], depth + 1) is { } changed) list[i] = changed;
                break;
            case JsonValue value when value.TryGetValue(out string? text) && text.Contains("Arguments", StringComparison.OrdinalIgnoreCase):
                try
                {
                    var inner = JsonNode.Parse(text);
                    if (inner is not (JsonObject or JsonArray)) break;
                    RemoveArguments(inner, depth + 1);
                    return inner.ToJsonString();
                }
                catch (System.Text.Json.JsonException) { /* An ordinary sentence. */ }
                break;
        }
        return null;
    }
}
