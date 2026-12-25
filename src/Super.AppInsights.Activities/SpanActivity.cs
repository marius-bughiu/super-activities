using System.Diagnostics;
using System.Globalization;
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

    /// <param name="span">The finished span.</param>
    /// <param name="settings">What the project permits to send.</param>
    /// <param name="role">The role that the exporter adds to the item.</param>
    /// <param name="shortened">Number of fields that were too long, including those of the exception.</param>
    internal static Activity Convert(SpanRecord span, AppInsightsSettings settings, CloudRole role, out int shortened)
    {
        var fields = new FieldLimits();
        fields.Add(role);
        // Every other span is internal, whatever kind the workflow chose. A second request would count as another job.
        var activity = Create(fields.Column("name", span.Name, FieldLimits.Name), span.TraceId, span.SpanId, span.ParentSpanId, span.Run.Trace.Sampled,
            span.IsJob ? ActivityKind.Server : ActivityKind.Internal);
        activity.SetStartTime(Utc(span.Start));
        activity.SetEndTime(Utc(span.End));
        if (span.Failed) activity.SetStatus(ActivityStatusCode.Error);

        var dimensions = Dimensions(span);
        var all = new List<KeyValuePair<string, object?>>(dimensions);
        if (span.IsJob)
        {
            all.AddRange(Identity(span.Run));
            // The exporter repeats the shortened name of a request as its operation.
            fields.Column("operation_Name", span.Name, FieldLimits.Name);
        }
        // The name of the other items has to match it.
        else if (span.Run.ProcessName is { } process)
            activity.SetTag(OperationName, fields.Column("operation_Name", process, FieldLimits.Name));
        // The portal lists failures by this code. An HTTP status does not exist here.
        var state = span.Attributes.FirstOrDefault(pair => pair.Key == (span.IsJob ? Names.RunOutcome : Names.ActivityState)).Value;
        if (span.IsJob) state ??= span.Failed ? nameof(RunOutcome.Faulted) : Unfinished;
        if (state is string code) state = fields.Column("resultCode", code, FieldLimits.Name);
        activity.SetTag(span.IsJob ? "microsoft.request.resultCode" : "microsoft.dependency.resultCode", state);

        if (settings.CaptureArguments && span.Arguments != null)
        {
            foreach (var (name, value) in span.Arguments)
                if (value is string text) all.Add(new(Names.ArgumentPrefix + name, text));
        }
        foreach (var link in fields.First(span.Links))
            activity.AddLink(new ActivityLink(new ActivityContext(ActivityTraceId.CreateFromString(link.Context.TraceId),
                ActivitySpanId.CreateFromString(link.Context.SpanId), (ActivityTraceFlags)(link.Context.Flags & TraceContext.SampledFlag),
                isRemote: true)));
        foreach (var (key, value) in fields.Dimensions(all)) activity.SetTag(key, value);
        int count = fields.Count;
        if (span.Fault is { } fault) AddException(fault, new(dimensions));
        foreach (var item in span.Events)
        {
            // The workflow chose to record this one, so nothing is known about a handler.
            if (item.Exception is not { } recorded) continue;
            var own = new Dictionary<string, object?>(dimensions);
            own.Remove(Names.FaultHandled);
            foreach (var (key, value) in item.Attributes) own[key] = value;
            AddException(recorded, own);
        }
        shortened = count;
        return activity;

        // An item of its own, with its own copy of the fields.
        void AddException(SpanFault exception, Dictionary<string, object?> own)
        {
            var limits = new FieldLimits();
            limits.Add(role);
            activity.AddEvent(Exception(span, exception, own, settings, limits));
            count += limits.Count;
        }
    }

    private static ActivityEvent Exception(SpanRecord span, SpanFault fault, Dictionary<string, object?> dimensions,
        AppInsightsSettings settings, FieldLimits fields)
    {
        // The name of a queue consumer's span is the queue.
        if (!span.IsConsumer) dimensions[Names.ActivityDisplayName] = span.Name;
        if (span.Run.WorkflowFileName is { } file) dimensions[Names.WorkflowFile] = file;
        var message = settings.CaptureExceptionMessages ? fault.Message : null;
        var type = fields.Column("type", fault.Type, FieldLimits.Name);
        message = fields.Column("message", string.IsNullOrWhiteSpace(message) ? NoMessage : message, FieldLimits.Message);
        return new("exception", Utc(fault.Time), new ActivityTagsCollection(fields.Dimensions(dimensions))
        {
            [Names.ExceptionType] = type,
            [Names.ExceptionMessage] = message,
        });
    }

    /// <summary>The events of the span for the table of Track Event. The exporter itself writes span events to the traces table.</summary>
    internal static IEnumerable<(string Name, DateTime Time, Dictionary<string, string> Properties)> Events(SpanRecord span)
    {
        foreach (var item in span.Events)
        {
            if (item.Exception != null) continue;
            var properties = Common(span).ToDictionary(static pair => pair.Key, static pair => (string)pair.Value!);
            foreach (var (key, value) in item.Attributes) properties[key] = Text(value) as string ?? System.Convert.ToString(value, CultureInfo.InvariantCulture)!;
            yield return (item.Name, Utc(item.Time), properties);
        }
    }

    // The exporter formats a number with the language of the Robot.
    private static object Text(object value) => value switch
    {
        bool flag => flag ? "true" : "false",
        double number => number.ToString(CultureInfo.InvariantCulture),
        _ => value,
    };

    // One operation can cover several jobs, so each item names its own.
    private static Dictionary<string, object?> Common(SpanRecord span)
    {
        var result = new Dictionary<string, object?> { [Names.SchemaVersion] = TelemetrySchema.Version };
        if (span.Run.JobId is { } job) result[Names.JobKey] = job.ToString("D");
        if (span.Run.Policy is { } policy)
        {
            result[Names.PolicyId] = policy.Id;
            result[Names.PolicyVersion] = policy.Version.ToString(CultureInfo.InvariantCulture);
            result[Names.PolicySha256] = policy.Sha256;
        }
        return result;
    }

    // On a span these conventions replace its name, type or result, and the exporter then leaves out the attribute.
    private static readonly string[] Conventions =
        ["az.", "client.", "db.", "gen_ai.", "http.", "messaging.", "net.", "network.", "peer.", "rpc.", "server.", "url."];

    // Link Trace From Item adds these to a consumer span. The exporter has no use for them and sends them unchanged.
    private static readonly string[] ConsumerFields =
        [Names.MessagingSystemName, Names.MessagingOperationName, Names.MessagingOperationType, Names.MessagingMessageId];

    private static string Dimension(string key) => Conventions.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ? AppInsightsDimensions.LegacyPropertyPrefix + key : AzureMonitorEventSink.Dimension(key);

    private static Dictionary<string, object?> Dimensions(SpanRecord span)
    {
        var result = Common(span);
        foreach (var (key, value) in span.Attributes)
        {
            // The custom event of the run summary has the document. A copy would cost up to 16 KB for each job.
            if (key == Names.RunSummary) continue;
            // The exporter consumes the standard name of the queue without sending it.
            var name = !span.IsConsumer ? Dimension(key) : key == Names.MessagingDestinationName ? Names.QueueName
                : ConsumerFields.Contains(key) ? key : Dimension(key);
            result[name] = Text(value);
        }
        return result;
    }

    private static IEnumerable<KeyValuePair<string, object?>> Identity(RunContext run) => new KeyValuePair<string, object?>[]
    {
        new(Names.ProcessKey, run.ProcessKey),
        new(Names.FolderName, run.FolderName),
        new(Names.RobotName, run.RobotName),
        new(Names.TenantName, run.TenantName),
        new(Names.OrganizationId, run.OrganizationId),
    }.Where(static pair => !string.IsNullOrWhiteSpace(pair.Value as string));

    // Activity ignores a time of another kind.
    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);
}
