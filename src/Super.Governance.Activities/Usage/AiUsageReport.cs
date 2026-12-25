using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Governance.Activities;

/// <summary>The usage of a run as a record for the sinks and as the outputs of Get AI Usage Summary.</summary>
internal static class AiUsageReport
{
    internal const string Kind = TelemetrySchema.Prefix + "ai.usage";
    internal const string SchemaVersion = "1.0.0";

    internal static SinkEvent Record(RunContext run, AiUsage usage, bool partial, ExtensionDispatchTrackingParticipant owner)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Record"] = owner.Policy.Redaction.PrepareRecord(ToJson(run, run.WorkflowInstanceId, usage, partial)),
            [TelemetryConventions.WorkflowInstanceId] = run.WorkflowInstanceId.ToString("D"),
            [TelemetryConventions.TraceId] = run.TraceId
        };
        if (run.JobId is { } job) fields[TelemetryConventions.JobKey] = job.ToString("D");
        return new(Kind, fields, DateTime.UtcNow);
    }

    /// <param name="usage">Null if nothing counts this run.</param>
    internal static string ToJson(RunContext? run, Guid instance, AiUsage? usage, bool partial = true)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", Kind);
            json.WriteString("schemaVersion", SchemaVersion);
            json.WriteBoolean("available", usage != null);
            json.WriteBoolean("partial", partial);
            json.WriteString("workflowInstanceId", instance);
            json.WriteString("jobId", run?.JobId?.ToString("D"));
            json.WriteString("traceId", run?.TraceId);
            json.WriteString("processName", run?.ProcessName);
            json.WriteNumber("segment", run?.Segment ?? 1);
            json.WritePropertyName("ai");
            (usage ?? new()).Write(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    internal static DataTable ToTable(AiUsage usage)
    {
        var table = new DataTable("AiUsage") { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add("Section", typeof(string));
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Value", typeof(double));
        table.Columns.Add("Detail", typeof(string));
        void Add(string section, string name, double? value, string? detail = null) =>
            table.Rows.Add(section, name, value ?? (object)DBNull.Value, detail ?? (object)DBNull.Value);

        Add("Note", "Note", null, AiUsage.Note);
        Add("Usage", "Calls", usage.Calls);
        Add("Usage", "Duration (ms)", usage.Duration.TotalMilliseconds);
        Add("Usage", "Input tokens", usage.InputTokens);
        Add("Usage", "Output tokens", usage.OutputTokens);
        foreach (var (code, amount) in usage.Units) Add("Units", code, (double)amount, "Estimate");
        foreach (var (code, amount) in usage.Cost) Add("Cost", code, (double)amount, "Reported by the caller");
        foreach (var group in usage.Groups) Add("Calls", group.Name, group.Calls, group.Kind);
        foreach (var budget in usage.Budgets)
            Add("Budget", budget.Name, (double)budget.Used, FormattableString.Invariant($"Limit {budget.Limit}{(budget.UsedUp ? ", used up" : null)}"));
        if (!usage.BudgetReadable) Add("Budget", "Configuration", null, "A budget cannot be read");
        return table;
    }
}
