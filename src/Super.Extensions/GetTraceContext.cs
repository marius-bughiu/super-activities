using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>Reads the W3C trace context that this job passes to other systems.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Gets the W3C trace context of this job, to continue its trace in another job, process or service.")]
public sealed class GetTraceContext : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get Trace Context";
    internal const string TraceParentDescription = "The traceparent value. Empty if Super Initialize did not run or tracking is off.";
    internal const string TraceStateDescription = "The tracestate value of the caller. Usually empty.";

    /// <summary>Creates an activity with optional outputs.</summary>
    public GetTraceContext() => DisplayName = DefaultDisplayName;

    /// <summary>The traceparent value, or an empty string without an active run.</summary>
    [Description(TraceParentDescription)]
    public OutArgument<string>? TraceParent { get; set; } = new();

    /// <summary>The tracestate that the caller sent, or an empty string.</summary>
    [Description(TraceStateDescription)]
    public OutArgument<string>? TraceState { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Writes both values without changing the run.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        var current = TraceContextSource.DispatcherFor(context, DefaultDisplayName)?.TraceContextFor(context.WorkflowInstanceId);
        TraceParent?.Set(context, current?.TraceParent ?? string.Empty);
        TraceState?.Set(context, current?.TraceState ?? string.Empty);
    }
}
