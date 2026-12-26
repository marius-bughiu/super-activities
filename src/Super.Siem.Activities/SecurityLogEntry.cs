using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Super.Extensions;
using static Super.Extensions.TelemetryConventions;

namespace Super.Siem.Activities;

/// <summary>
/// A record as a Windows event. The event log and ETW share the ID, the level and two strings: a text
/// for people and the JSON record for programs. docs/event-log.md publishes the IDs and this order.
/// </summary>
internal sealed record SecurityLogEntry(int Id, string Message, string Record)
{
    // Windows accepts 31,839 characters in a string of the event log and 64 KB in a whole ETW event.
    internal const int MaxRecord = 16 * 1024;

    // Never change or reuse an ID. Event 1 is the entry that Register-SuperEventLog.ps1 writes.
    internal static readonly IReadOnlyDictionary<string, int> Ids = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["run.started"] = 100, ["run.completed"] = 101, ["run.faulted"] = 102,
        ["credential.read"] = 110, ["asset.read"] = 111, ["secret.read"] = 112,
        ["http.request"] = 120, ["mail.send"] = 121,
        ["file.write"] = 130, ["file.move"] = 131, ["file.delete"] = 132,
        ["process.start"] = 140, ["code.invoke"] = 141, ["powershell.invoke"] = 142, ["python.invoke"] = 143,
        ["database.execute"] = 150, ["ui.target"] = 160,
        ["ai.invoke"] = 170, ["mcp.invoke"] = 171, [SecurityRecord.AiCallKind] = 172, [SecurityRecord.AiBudgetKind] = 190,
        [SecurityRecord.AiUsageKind] = 191,
        ["business"] = 200, ["test"] = 201,
        [CentralPolicy.RejectedKind] = 202, [CentralPolicy.UnavailableKind] = 203, [CentralPolicy.GapKind] = 204,
        [SecurityRecord.TenantAuditKind] = 210, [SecurityRecord.OrganizationAuditKind] = 211, [SecurityRecord.JobCreatedKind] = 212,
        [SecurityRecord.JobStartedKind] = 213, [SecurityRecord.JobCompletedKind] = 214, [SecurityRecord.JobFaultedKind] = 215,
        [SecurityRecord.JobStoppedKind] = 216
    };

    private static readonly (string Label, string Field)[] Lines =
    [
        ("Process", ServiceName), ("Version", ServiceVersion), ("Job", JobKey), ("Step", ActivityDisplayName),
        ("Activity", ActivityClrType), ("Exception", ExceptionType), ("Label", SecurityRecord.Label),
        ("AI call", SecurityRecord.Ai + "outcome"), ("Model", "gen_ai.request.model"), ("Tool", "gen_ai.tool.name"),
        ("AI budget", SecurityRecord.Ai + "budget_name"), ("Limit", SecurityRecord.Ai + "budget_limit"), ("Used", SecurityRecord.Ai + "budget_used"),
        ("AI calls", RunAiCalls),
        ("Policy", PolicyId), ("Policy version", PolicyVersion), ("Reason", SecurityRecord.Prefix + "policy_reason"),
        ("Subject", SecurityRecord.Prefix + "policy_subject"), ("Applied", SecurityRecord.Prefix + "policy_applied"),
        ("Component", SecurityRecord.OrchestratorPrefix + "component"), ("Action", SecurityRecord.OrchestratorPrefix + "action"),
        ("Message", SecurityRecord.OrchestratorPrefix + "message"),
        ("Folder", FolderName), ("Robot", RobotName), ("User", SecurityRecord.UserName), ("Machine", HostName),
        ("Executor PID", SecurityRecord.ExecutorPid), ("Executor created", SecurityRecord.ExecutorCreated),
        ("Fields left out", SecurityRecord.OmittedFields)
    ];

    // The record names every end without an unhandled fault run.completed. A filter in Windows can read the ID and
    // the level but not the outcome, so a run that was aborted or terminated has an ID of its own.
    private const int AbortedRun = 103;

    internal bool IsError => Id is 102 or AbortedRun or 202 or 203 or 204;

    /// <summary>Read everything from the finished record, so an event cannot say more than its record does.</summary>
    internal static SecurityLogEntry From(SinkEvent item)
    {
        string record = Fit(Escape(item.Properties["Record"]), MaxRecord);
        var fields = JsonNode.Parse(record)!.AsObject();
        string kind = fields[SecurityRecord.Name]!.GetValue<string>(), outcome = fields[SecurityRecord.Outcome]!.GetValue<string>();
        bool aborted = kind == "run.completed" && outcome is "Aborted" or "Terminated";
        var message = new StringBuilder(kind).Append(": ").Append(outcome);
        foreach (var (label, field) in Lines)
            if (fields[field] is { } value) message.Append("\r\n").Append(label).Append(": ").Append(OneLine(value.ToString()));
        return new(aborted ? AbortedRun : Ids[kind], message.ToString(), record);
    }

    /// <summary>
    /// A record of at most <paramref name="limit"/> characters. A longer one loses inputs and business
    /// properties first and then other long texts, and says how many. IDs, times and numbers stay.
    /// </summary>
    internal static string Fit(string json, int limit)
    {
        if (json.Length <= limit) return json;
        var fields = JsonNode.Parse(json)!.AsObject();
        // The IDs of an activity grow with the depth of the workflow. They fit unless a host makes up its own.
        static int Rank(string name) => name.StartsWith(ArgumentPrefix, StringComparison.Ordinal) ||
            name.StartsWith(PropertyPrefix, StringComparison.Ordinal) ? 0
            : name is ActivityId or ActivityInstanceId or OrganizationId ? 2 : 1;
        // The chain fields identify a record like its ID does. Without them the copy could not be found in the chain.
        var longest = fields.Where(field => !field.Key.StartsWith(TelemetrySchema.Prefix + "audit.chain.", StringComparison.Ordinal))
            .Select(field => (Name: field.Key, Length: field.Value!.ToJsonString().Length, Rank: Rank(field.Key)))
            .Where(field => field.Length > 40 || field.Rank == 0)
            .OrderBy(field => field.Rank).ThenByDescending(field => field.Length).ToArray();
        for (int omitted = 0; omitted < longest.Length && json.Length > limit;)
        {
            fields.Remove(longest[omitted++].Name);
            fields[SecurityRecord.OmittedFields] = omitted;
            json = Escape(fields.ToJsonString());
        }
        return json;
    }

    // Event Viewer replaces %1 in any string of an event. A percent sign in JSON is always inside a text.
    private static string Escape(string json) => json.Replace("%", "\\u0025");

    // A line break in a name must not look like another line of the message.
    private static string OneLine(string text) =>
        Regex.Replace(Regex.Replace(text, @"[\p{Cc}\p{Zl}\p{Zp}]+", " "), "%(?=[%0-9])", "% ");
}
