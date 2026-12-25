using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.Diagnostics.Activities;

internal sealed record SlowActivity(string Name, string Type, string Instance, string State, DateTime Start, TimeSpan Duration);

internal sealed record ExceptionGroup(string Type, FaultKind Kind, string Activity, long Handled, long Unhandled, string? Message);

/// <summary>A finished copy of the counts. All text has passed the redaction policy.</summary>
internal sealed record SummaryReport
{
    internal const string SchemaVersion = "1.0.0";
    // Application Insights cuts longer property values, which would leave invalid JSON.
    internal const int MaxLength = 8192;
    private const int MaxText = 128, MaxMessage = 256;
    // With this many sinks the document fits even if every list is empty. The others appear as one sum.
    internal const int MaxSinks = 16;
    // Names in other languages stay short. Characters that matter in HTML are still escaped.
    private static readonly JsonWriterOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    internal bool Available { get; init; }
    internal bool Partial { get; init; } = true;
    internal RunContext? Run { get; init; }
    internal Guid WorkflowInstanceId { get; init; }
    internal string? ProcessName { get; init; }
    internal int Segment { get; init; } = 1;
    internal bool Suspended { get; init; }
    internal RunOutcome? Outcome { get; init; }
    internal DateTime? Start { get; init; }
    internal DateTime End { get; init; }
    internal bool Gaps { get; init; }
    internal long Executed { get; init; }
    internal long Closed { get; init; }
    internal long Faulted { get; init; }
    internal long Canceled { get; init; }
    internal long NotStarted { get; init; }
    internal long Retried { get; init; }
    internal long Hidden { get; init; }
    internal IReadOnlyList<SlowActivity> Slowest { get; init; } = [];
    internal bool FaultsObserved { get; init; }
    internal long Handled { get; init; }
    internal long Unhandled { get; init; }
    internal long Undecided { get; init; }
    internal long Withheld { get; init; }
    internal long OtherExceptions { get; init; }
    internal IReadOnlyList<ExceptionGroup> Exceptions { get; init; } = [];
    internal long Successful { get; init; }
    internal long FailedBusiness { get; init; }
    internal long FailedApplication { get; init; }
    internal long UnknownTransactions { get; init; }
    /// <summary>Null unless the Governance package counts AI calls.</summary>
    internal AiUsage? AiUsage { get; init; }
    internal SuperStatus Status { get; init; } = new();

    private TimeSpan Duration => Start is { } start && End > start ? End - start : TimeSpan.Zero;

    /// <summary>One line of JSON. Lists lose their last entries if the text would be too long for a sink.</summary>
    internal string ToJson()
    {
        for (int entries = Math.Max(Slowest.Count, Exceptions.Count); ; entries--)
        {
            var text = Write(entries);
            if (text.Length <= MaxLength || entries == 0) return text;
        }
    }

    private string Write(int entries)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Json))
        {
            json.WriteStartObject();
            json.WriteString("type", RunSummaryExtension.Kind);
            json.WriteString("schemaVersion", SchemaVersion);
            json.WriteBoolean("available", Available);
            json.WriteBoolean("partial", Partial);
            json.WriteBoolean("gaps", Gaps);
            json.WriteBoolean("truncated", entries < Slowest.Count || entries < Exceptions.Count || Status.Sinks.Count > MaxSinks);
            json.WriteString("workflowInstanceId", Run?.WorkflowInstanceId ?? WorkflowInstanceId);
            if (Run?.JobId is { } job) json.WriteString("jobId", job);
            else json.WriteNull("jobId");
            json.WriteString("traceId", Run?.TraceId);
            json.WriteString("processName", Clip(ProcessName));
            json.WriteNumber("segment", Segment);
            json.WriteBoolean("suspended", Suspended);
            json.WriteString("outcome", Outcome?.ToString());
            if (Start is { } start)
            {
                json.WriteString("startTime", start);
                json.WriteString("endTime", End);
            }
            else
            {
                json.WriteNull("startTime");
                json.WriteNull("endTime");
            }
            json.WriteNumber("durationMs", Duration.TotalMilliseconds);
            if (Status.PolicyId != null)
            {
                json.WriteStartObject("policy");
                json.WriteString("id", Status.PolicyId);
                json.WriteNumber("version", Status.PolicyVersion!.Value);
                json.WriteString("sha256", Status.PolicySha256);
                json.WriteEndObject();
            }

            json.WriteStartObject("activities");
            json.WriteNumber("executed", Executed);
            json.WriteNumber("closed", Closed);
            json.WriteNumber("faulted", Faulted);
            json.WriteNumber("canceled", Canceled);
            json.WriteNumber("notStarted", NotStarted);
            json.WriteNumber("retried", Retried);
            json.WriteNumber("hidden", Hidden);
            json.WriteEndObject();

            json.WriteStartArray("slowest");
            foreach (var item in Slowest.Take(entries))
            {
                json.WriteStartObject();
                json.WriteString("displayName", Clip(item.Name));
                json.WriteString("activityType", Clip(item.Type));
                json.WriteString("instanceId", item.Instance);
                json.WriteString("state", item.State);
                json.WriteString("startTime", item.Start);
                json.WriteNumber("durationMs", item.Duration.TotalMilliseconds);
                json.WriteEndObject();
            }
            json.WriteEndArray();

            json.WriteStartObject("exceptions");
            json.WriteBoolean("observed", FaultsObserved);
            json.WriteNumber("handled", Handled);
            json.WriteNumber("unhandled", Unhandled);
            json.WriteNumber("undecided", Undecided);
            json.WriteNumber("withheld", Withheld);
            json.WriteNumber("other", OtherExceptions);
            json.WriteStartArray("groups");
            foreach (var item in Exceptions.Take(entries))
            {
                json.WriteStartObject();
                json.WriteString("exceptionType", Clip(item.Type));
                json.WriteString("kind", item.Kind.ToString());
                json.WriteString("displayName", Clip(item.Activity));
                json.WriteNumber("handled", item.Handled);
                json.WriteNumber("unhandled", item.Unhandled);
                json.WriteString("message", Clip(item.Message, MaxMessage));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();

            json.WriteStartObject("transactions");
            json.WriteNumber("successful", Successful);
            json.WriteNumber("failedBusiness", FailedBusiness);
            json.WriteNumber("failedApplication", FailedApplication);
            json.WriteNumber("unknown", UnknownTransactions);
            json.WriteEndObject();

            if (AiUsage != null)
            {
                json.WritePropertyName("ai");
                AiUsage.Write(json);
            }

            json.WriteStartObject("health");
            json.WriteNumber("extensionErrors", Status.ExtensionErrors);
            json.WriteNumber("dispatcherErrors", Status.DispatcherErrors);
            json.WriteNumber("unmappedActivities", Status.UnmappedActivities);
            json.WriteStartObject("volume");
            json.WriteNumber("selected", Status.Volume.Selected);
            json.WriteNumber("filtered", Status.Volume.Filtered);
            json.WriteNumber("sampledOut", Status.Volume.SampledOut);
            json.WriteNumber("limited", Status.Volume.Limited);
            json.WriteNumber("overflowDropped", Status.Volume.OverflowDropped);
            json.WriteNumber("discarded", Status.Volume.Discarded);
            json.WriteEndObject();
            // The sinks that lost the most stay visible.
            var listed = Status.Sinks.Count <= MaxSinks ? Status.Sinks
                : Status.Sinks.OrderByDescending(static sink => sink.Dropped + sink.Failed).Take(MaxSinks)
                    .OrderBy(static sink => sink.Name, StringComparer.Ordinal).ToArray();
            json.WriteStartArray("sinks");
            foreach (var sink in listed)
            {
                json.WriteStartObject();
                json.WriteString("name", sink.Name);
                WriteCounters(json, [sink]);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            var others = Status.Sinks.Except(listed).ToArray();
            json.WriteStartObject("otherSinks");
            json.WriteNumber("count", others.Length);
            WriteCounters(json, others);
            json.WriteEndObject();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteCounters(Utf8JsonWriter json, SuperSinkStatus[] sinks)
    {
        json.WriteNumber("accepted", sinks.Sum(static sink => sink.Accepted));
        json.WriteNumber("exported", sinks.Sum(static sink => sink.Exported));
        json.WriteNumber("dropped", sinks.Sum(static sink => sink.Dropped));
        json.WriteNumber("failed", sinks.Sum(static sink => sink.Failed));
        json.WriteNumber("pending", sinks.Sum(static sink => sink.Pending));
    }

    private static string? Clip(string? text, int limit = MaxText) => text == null || text.Length <= limit ? text
        : text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];

    /// <summary>For the job span. The segment and the outcome have attributes of their own there.</summary>
    internal IReadOnlyList<KeyValuePair<string, object>> ToAttributes(string json)
    {
        var result = new List<KeyValuePair<string, object>>
        {
            new(Names.RunSummary, json),
            new(Names.RunActivitiesExecuted, Executed),
            new(Names.RunActivitiesFaulted, Faulted),
            new(Names.RunActivitiesCanceled, Canceled),
            new(Names.RunActivitiesRetried, Retried),
            new(Names.RunSinksDropped, Status.Sinks.Sum(static sink => sink.Dropped)),
            new(Names.RunSinksFailed, Status.Sinks.Sum(static sink => sink.Failed))
        };
        if (FaultsObserved)
        {
            result.Add(new(Names.RunExceptionsHandled, Handled));
            result.Add(new(Names.RunExceptionsUnhandled, Unhandled));
        }
        if (Successful + FailedBusiness + FailedApplication + UnknownTransactions > 0)
        {
            result.Add(new(Names.RunTransactionsSuccessful, Successful));
            result.Add(new(Names.RunTransactionsFailedBusiness, FailedBusiness));
            result.Add(new(Names.RunTransactionsFailedApplication, FailedApplication));
            result.Add(new(Names.RunTransactionsUnknown, UnknownTransactions));
        }
        return result;
    }

    /// <summary>The same data in rows for a message or a spreadsheet.</summary>
    internal DataTable ToTable()
    {
        var table = new DataTable("RunSummary") { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add("Section", typeof(string));
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Value", typeof(double));
        table.Columns.Add("Detail", typeof(string));
        void Add(string section, string name, double? value, string? detail = null) =>
            table.Rows.Add(section, name, value ?? (object)DBNull.Value, detail ?? (object)DBNull.Value);

        Add("Run", "Available", null, Available.ToString());
        Add("Run", "Partial", null, Partial.ToString());
        Add("Run", "Gaps", null, Gaps.ToString());
        Add("Run", "Process", null, ProcessName);
        Add("Run", "Job ID", null, Run?.JobId?.ToString("D"));
        Add("Run", "Segment", Segment);
        Add("Run", "Duration (ms)", Duration.TotalMilliseconds);
        if (Status.PolicyId != null) Add("Run", "Policy version", Status.PolicyVersion, $"{Status.PolicyId}, SHA-256 {Status.PolicySha256}");
        Add("Activities", "Executed", Executed);
        Add("Activities", "Closed", Closed);
        Add("Activities", "Faulted", Faulted);
        Add("Activities", "Canceled", Canceled);
        Add("Activities", "Not started", NotStarted);
        Add("Activities", "Retried", Retried);
        Add("Activities", "Hidden", Hidden);
        foreach (var item in Slowest) Add("Slowest (ms)", item.Name, item.Duration.TotalMilliseconds, $"{item.State}, {item.Type}");
        Add("Exceptions", "Observed", null, FaultsObserved.ToString());
        Add("Exceptions", "Handled", Handled);
        Add("Exceptions", "Unhandled", Unhandled);
        Add("Exceptions", "Undecided", Undecided);
        Add("Exceptions", "Withheld", Withheld);
        Add("Exceptions", "Other", OtherExceptions);
        foreach (var item in Exceptions)
            Add("Exception group", item.Type, item.Handled + item.Unhandled,
                $"{item.Kind}, {item.Activity}{(item.Message == null ? null : ": " + item.Message)}");
        Add("Transactions", "Successful", Successful);
        Add("Transactions", "Failed (business)", FailedBusiness);
        Add("Transactions", "Failed (application)", FailedApplication);
        Add("Transactions", "Unknown", UnknownTransactions);
        if (AiUsage is { } ai)
        {
            Add("AI (estimate)", "Calls", ai.Calls);
            Add("AI (estimate)", "Input tokens", ai.InputTokens);
            Add("AI (estimate)", "Output tokens", ai.OutputTokens);
            foreach (var (code, amount) in ai.Units) Add("AI (estimate)", code, (double)amount, "Units");
            foreach (var (code, amount) in ai.Cost) Add("AI (estimate)", code, (double)amount, "Cost");
        }
        Add("Health", "Extension errors", Status.ExtensionErrors);
        Add("Health", "Dispatcher errors", Status.DispatcherErrors);
        Add("Health", "Unmapped activities", Status.UnmappedActivities);
        Add("Volume", "Selected", Status.Volume.Selected);
        Add("Volume", "Filtered", Status.Volume.Filtered);
        Add("Volume", "Sampled out", Status.Volume.SampledOut);
        Add("Volume", "Limited", Status.Volume.Limited);
        Add("Volume", "Overflow dropped", Status.Volume.OverflowDropped);
        Add("Volume", "Discarded", Status.Volume.Discarded);
        foreach (var sink in Status.Sinks)
        {
            Add("Sink", sink.Name + " accepted", sink.Accepted);
            Add("Sink", sink.Name + " exported", sink.Exported);
            Add("Sink", sink.Name + " dropped", sink.Dropped);
            Add("Sink", sink.Name + " failed", sink.Failed);
            Add("Sink", sink.Name + " pending", sink.Pending);
        }
        return table;
    }
}
