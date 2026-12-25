using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Orchestrator;
using static Super.Extensions.SecurityRecord;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities;

/// <summary>One event that Orchestrator reported, ready for every destination.</summary>
internal sealed record OrchestratorRecord(SecurityRecord Record, DateTimeOffset Time, Guid Id)
{
    /// <summary>The form in which a checkpoint remembers the event.</summary>
    internal string Key => OrchestratorRecords.Short(Id.ToByteArray());
}

/// <summary>
/// Turns the records of one list into security events. docs/orchestrator-events.md and the record format publish the mapping.
/// </summary>
internal sealed class OrchestratorRecords(OrchestratorEventSource source, OrchestratorEventList list,
    ValueRedaction policy, RunConfiguration? settings, bool raw)
{
    /// <summary>
    /// The events of one window in the order of their times. A job can have been created before the window and end after
    /// it, so each of its events counts only in the window that holds its own time.
    /// </summary>
    internal OrchestratorRecord[] Map(OrchestratorWindow window, DateTimeOffset from) => [.. window.Records
        .SelectMany(item => source == OrchestratorEventSource.Jobs ? Job(item) : [Audit(item)])
        .Where(item => item.Time >= from && item.Time < window.To).OrderBy(item => item.Time)];

    private OrchestratorRecord Audit(JsonElement item)
    {
        string? Value(string name) => Text(item, name);
        if (source == OrchestratorEventSource.TenantAudit)
        {
            var tenant = Create(item, TenantAuditKind, "Reported", Value("ExecutionTime"), Value("Id"));
            Describe(tenant.Record, Value("UserName"), null, null, Value("Component"), Value("Action"), Value("OperationText"));
            tenant.Record.AddMessage(OrchestratorPrefix + "entity_name", Value("DisplayName"));
            tenant.Record.AddId(OrchestratorPrefix + "entity_id", Value("EntityId"));
            return tenant;
        }
        if (source == OrchestratorEventSource.OrganizationAudit)
        {
            // These records have no ID. The whole text stands for it.
            var classic = Create(item, OrganizationAuditKind, "Reported", Value("createdOn"), null);
            Describe(classic.Record, Value("userName"), Value("email"), Value("source"), Value("category"), Value("action"), Value("message"));
            return classic;
        }
        var outcome = Value("status") switch { "0" => "Closed", "1" => "Faulted", _ => "Reported" };
        var unified = Create(item, OrganizationAuditKind, outcome, Value("createdOn"), Value("id"));
        Describe(unified.Record, Value("actorName"), Value("actorEmail"), Value("eventSource"), Value("eventTarget"), Value("eventType"), Value("eventSummary"));
        unified.Record.Add(TenantName, Value("tenantName"));
        unified.Record.AddId(OrganizationId, Value("organizationId"));
        if (item.TryGetProperty("clientInfo", out var client) && client.ValueKind == JsonValueKind.Object)
            unified.Record.AddIdentity(OrchestratorPrefix + "client_ip", Text(client, "ipAddress"));
        return unified;
    }

    private static void Describe(SecurityRecord record, string? user, string? email, string? service, string? component, string? action, string? message)
    {
        record.AddIdentity(UserName, user);
        record.AddIdentity(OrchestratorPrefix + "user_email", email);
        record.Add(OrchestratorPrefix + "service", service);
        record.Add(OrchestratorPrefix + "component", component);
        record.Add(OrchestratorPrefix + "action", action);
        record.AddMessage(OrchestratorPrefix + "message", message);
    }

    private IEnumerable<OrchestratorRecord> Job(JsonElement item)
    {
        var state = Text(item, "State");
        (string Kind, string Outcome, string Field)?[] events =
        [
            (JobCreatedKind, "Reported", "CreationTime"), (JobStartedKind, "Started", "StartTime"),
            // Any other state with an end time is not final. The event follows when the job has ended.
            state switch
            {
                "Successful" => (JobCompletedKind, "Closed", "EndTime"),
                "Faulted" => (JobFaultedKind, "Faulted", "EndTime"),
                "Stopped" => (JobStoppedKind, "Canceled", "EndTime"),
                _ => null
            }
        ];
        foreach (var entry in events)
        {
            if (entry is not var (kind, outcome, field) || Text(item, field) is not { } time) continue;
            var job = Create(item, kind, outcome, time, Text(item, "Id"));
            if (Guid.TryParse(Text(item, "Key"), out var key)) job.Record.AddId(JobKey, key.ToString("D"));
            job.Record.Add(ServiceName, Text(item, "ReleaseName"));
            job.Record.Add(HostName, Text(item, "HostMachineName"));
            job.Record.Add(FolderName, Text(item, "OrganizationUnitFullyQualifiedName"));
            job.Record.Add(OrchestratorPrefix + "job_source", Text(item, "SourceType"));
            // The state belongs to the time of the reading, which is much later than the start.
            if (field == "EndTime") job.Record.Add(OrchestratorPrefix + "job_state", state);
            yield return job;
        }
    }

    private OrchestratorRecord Create(JsonElement item, string kind, string outcome, string? time, string? id)
    {
        if (time == null || OrchestratorClient.ParseTime(time) is not { } at) throw OrchestratorException.InvalidResponse();
        var unique = CreateId(list.Address, id ?? item.GetRawText(), kind, at);
        var record = new SecurityRecord(policy, settings, at.UtcDateTime, kind, outcome, unique);
        record.Add(OrchestratorPrefix + "source", source switch
        {
            OrchestratorEventSource.TenantAudit => "tenant_audit",
            OrchestratorEventSource.OrganizationAudit => "organization_audit",
            OrchestratorEventSource.UnifiedOrganizationAudit => "unified_organization_audit",
            _ => "jobs"
        });
        record.Add(OrchestratorPrefix + "url", list.Root.AbsoluteUri);
        record.AddId(OrchestratorPrefix + "record_id", id);
        if (raw) record.AddRaw(JsonNode.Parse(item.GetRawText())!);
        return new(record, at, unique);
    }

    /// <summary>
    /// The same event gets the same ID in every run, so a receiver can remove a duplicate. The time takes part because a
    /// job that was suspended starts again.
    /// </summary>
    internal static Guid CreateId(string address, string record, string kind, DateTimeOffset time)
    {
        var bytes = Digest(address, record, kind, time.UtcTicks.ToString(CultureInfo.InvariantCulture))[..16];
        // Version 8 of RFC 9562 is for IDs that an application defines.
        bytes[6] = (byte)(bytes[6] & 0x0F | 0x80);
        bytes[8] = (byte)(bytes[8] & 0x3F | 0x80);
        return new(Convert.ToHexString(bytes));
    }

    // Nothing secret goes in, and nobody can read a value back from a random-looking ID alone. The JSON keeps the parts apart.
    internal static byte[] Digest(params string[] parts) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts));

    internal static string Short(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes[..16])[..22];

    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    } : null;
}
