using System.Diagnostics;
using System.Reflection;
using Super.Extensions;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.AppInsights.Activities;

/// <summary>
/// Converts a finished span to the type that the Azure Monitor trace exporter reads. The job becomes a request,
/// every activity a dependency and a fault an exception.
/// </summary>
internal static class SpanActivity
{
    // The exporter drops an exception without a message.
    internal const string NoMessage = "The message was not captured.";
    internal const string OperationName = "microsoft.operation_name";
    // A request has to say whether it succeeded, so a run that ended without an outcome needs a code of its own.
    internal const string Unfinished = "Unfinished";

    // .NET has no public way to give an activity the ID that children and other sinks already use.
    // Starting one would also publish it to every listener of the host.
    private static readonly FieldInfo? SpanId = Field("_spanId"), ParentSpanId = Field("_parentSpanId");
    private static readonly MethodInfo? Kind = typeof(Activity).GetProperty(nameof(Activity.Kind))?.GetSetMethod(nonPublic: true);

    private static FieldInfo? Field(string name) => typeof(Activity).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>False if a different version of the diagnostics library keeps these members elsewhere.</summary>
    internal static bool Supported { get; set; } = Probe();

    private static bool Probe()
    {
        const string trace = "0af7651916cd43dd8448eb211c80319c", span = "b7ad6b7169203331", parent = "00f067aa0ba902b7";
        try
        {
            var child = Create("probe", trace, span, parent, sampled: true, ActivityKind.Server);
            var root = Create("probe", trace, span, null, sampled: true, ActivityKind.Internal);
            return child.Kind == ActivityKind.Server && child.TraceId.ToHexString() == trace &&
                child.SpanId.ToHexString() == span && child.ParentSpanId.ToHexString() == parent && root.ParentSpanId == default;
        }
        catch (Exception) { return false; }
    }

    private static Activity Create(string name, string trace, string span, string? parent, bool sampled, ActivityKind kind)
    {
        var activity = new Activity(name);
        activity.SetParentId(ActivityTraceId.CreateFromString(trace), parent == null ? default : ActivitySpanId.CreateFromString(parent),
            sampled ? ActivityTraceFlags.Recorded : ActivityTraceFlags.None);
        SpanId!.SetValue(activity, span);
        // The public method stores zeros, which the exporter would send as the ID of a parent.
        if (parent == null) ParentSpanId!.SetValue(activity, null);
        Kind!.Invoke(activity, [kind]);
        return activity;
    }

    internal static Activity Convert(SpanRecord span, AppInsightsSettings settings)
    {
        // Every activity is internal, also one that consumes queue items. A second request would count as another job.
        var activity = Create(span.Name, span.TraceId, span.SpanId, span.ParentSpanId, span.Run.Trace.Sampled,
            span.IsJob ? ActivityKind.Server : ActivityKind.Internal);
        activity.SetStartTime(Utc(span.Start));
        activity.SetEndTime(Utc(span.End));
        if (span.Failed) activity.SetStatus(ActivityStatusCode.Error);

        var dimensions = Dimensions(span);
        foreach (var (key, value) in dimensions) activity.SetTag(key, value);
        if (span.IsJob)
        {
            foreach (var (key, value) in Identity(span.Run)) activity.SetTag(key, value);
        }
        // A request names its own operation. The name of the other items has to match it.
        else if (span.Run.ProcessName is { } process) activity.SetTag(OperationName, process);
        // The portal lists failures by this code. An HTTP status does not exist here.
        var state = span.Attributes.FirstOrDefault(pair => pair.Key == (span.IsJob ? Names.RunOutcome : Names.ActivityState)).Value;
        if (span.IsJob) state ??= span.Failed ? nameof(RunOutcome.Faulted) : Unfinished;
        activity.SetTag(span.IsJob ? "microsoft.request.resultCode" : "microsoft.dependency.resultCode", state);

        if (span.Fault is { } fault) activity.AddEvent(Exception(span, fault, dimensions, settings));
        if (settings.CaptureArguments && span.Arguments != null)
        {
            foreach (var (name, value) in span.Arguments)
                if (value is string text) activity.SetTag(Names.ArgumentPrefix + name, text);
        }
        foreach (var link in span.Links)
            activity.AddLink(new ActivityLink(new ActivityContext(ActivityTraceId.CreateFromString(link.Context.TraceId),
                ActivitySpanId.CreateFromString(link.Context.SpanId), (ActivityTraceFlags)(link.Context.Flags & TraceContext.SampledFlag),
                isRemote: true)));
        return activity;
    }

    private static ActivityEvent Exception(SpanRecord span, SpanFault fault, Dictionary<string, object?> dimensions,
        AppInsightsSettings settings)
    {
        var message = settings.CaptureExceptionMessages ? fault.Message : null;
        var tags = new ActivityTagsCollection(dimensions)
        {
            [Names.ExceptionType] = fault.Type,
            [Names.ExceptionMessage] = string.IsNullOrWhiteSpace(message) ? NoMessage : message,
        };
        // The name of a queue consumer's span is the queue.
        if (!span.IsConsumer) tags[Names.ActivityDisplayName] = span.Name;
        if (span.Run.WorkflowFileName is { } file) tags[Names.WorkflowFile] = file;
        return new("exception", Utc(fault.Time), tags);
    }

    // One operation can cover several jobs, so each item names its own.
    private static Dictionary<string, object?> Dimensions(SpanRecord span)
    {
        var result = new Dictionary<string, object?> { [Names.SchemaVersion] = TelemetrySchema.Version };
        if (span.Run.JobId is { } job) result[Names.JobKey] = job.ToString("D");
        // The exporter consumes the standard name of the queue without sending it.
        foreach (var (key, value) in span.Attributes)
        {
            // The custom event of the run summary has the document. A copy would cost up to 16 KB for each job.
            if (key == Names.RunSummary) continue;
            result[key == Names.MessagingDestinationName ? Names.QueueName : key] = value is bool flag ? flag ? "true" : "false" : value;
        }
        return result;
    }

    private static IEnumerable<KeyValuePair<string, string>> Identity(RunContext run) => new KeyValuePair<string, string?>[]
    {
        new(Names.ProcessKey, run.ProcessKey),
        new(Names.FolderName, run.FolderName),
        new(Names.RobotName, run.RobotName),
        new(Names.TenantName, run.TenantName),
        new(Names.OrganizationId, run.OrganizationId),
    }.Where(static pair => !string.IsNullOrWhiteSpace(pair.Value))!;

    // Activity ignores a time of another kind.
    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);
}
