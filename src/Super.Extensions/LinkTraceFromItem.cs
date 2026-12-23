using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>
/// Links the activity around this step to the trace of the job that added the queue item. The link
/// joins both traces and keeps each job's own trace ID.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Links the container of this step to the trace that added a queue item. Place it first in the Sequence that processes the item.")]
public sealed class LinkTraceFromItem : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Link Trace From Item";
    internal const string SpecificContentDescription = "SpecificContent of the queue item. An item without a traceparent entry is ignored.";
    internal const string QueueNameDescription = "Optional queue name for the span of the container.";
    internal const string ItemIdDescription = "Optional ID of the queue item, such as its key. Do not use a reference with personal data.";
    internal const string LinkedDescription = "True if the item names a trace and this job sends its own. A span has room for 128 links.";

    /// <summary>Creates an activity with optional identification of the queue item.</summary>
    public LinkTraceFromItem() => DisplayName = DefaultDisplayName;

    /// <summary>The values of the queue item, including the context that Inject Trace Context added.</summary>
    [RequiredArgument]
    [Description(SpecificContentDescription)]
    public InArgument<Dictionary<string, object>>? SpecificContent { get; set; }

    /// <summary>Optional queue name. It passes the redaction policy.</summary>
    [Description(QueueNameDescription)]
    public InArgument<string>? QueueName { get; set; }

    /// <summary>Optional ID of the queue item. It passes the redaction policy.</summary>
    [Description(ItemIdDescription)]
    public InArgument<string>? ItemId { get; set; }

    /// <summary>True if the item names a trace and this job sends its own. A span has room for 128 links.</summary>
    [Description(LinkedDescription)]
    public OutArgument<bool>? Linked { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Requests the link. A missing or malformed context never fails the job.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        bool linked = false;
        if (TraceContextSource.DispatcherFor(context, DefaultDisplayName) is { } dispatcher &&
            SpecificContent?.Get(context) is { } item && Text(item, TraceContext.TraceParentKey) is { } parent)
        {
            bool valid = TraceContext.TryParse(parent, Text(item, TraceContext.TraceStateKey), out var producer, out bool stateRejected);
            // Anybody who can add a queue item chooses this text. Never repeat it.
            if (!valid || stateRejected)
                SuperExtensions.LogDiagnostic(context, TraceContextSource.DiagnosticCode,
                    "Super ignored a malformed trace context in a queue item.");
            linked = valid && dispatcher.LinkFrom(context.ActivityInstanceId, producer!, QueueName?.Get(context), ItemId?.Get(context));
        }
        Linked?.Set(context, linked);
    }

    private static string? Text(Dictionary<string, object> item, string name)
    {
        foreach (var (key, value) in item)
            if (key.Equals(name, StringComparison.OrdinalIgnoreCase) && value?.ToString() is { } text && !string.IsNullOrWhiteSpace(text))
                return text;
        return null;
    }
}
