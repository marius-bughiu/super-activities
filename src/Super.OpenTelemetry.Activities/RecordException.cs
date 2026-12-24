using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Adds an exception event to the innermost Start Span around this step, or to the span of the job without one. The
/// event has the type of the exception and, if the destination opted in, its filtered message. It never has the
/// stack trace, and the exception itself stays unchanged for a later Rethrow.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Records an exception on the current span, for example inside a Catch. The exception and its stack trace stay unchanged.")]
public sealed class RecordException : CodeActivity, ISpanStep, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Record Exception";
    internal const string ExceptionDescription = "The exception to record, such as the variable of a Catch. The event has its type. Its message needs the option of the destination.";
    internal const string SetErrorStatusDescription = "Give the span the status Error. Leave it off if the workflow recovered. Without a Start Span this marks the whole job as failed in the trace.";

    /// <summary>Creates the activity without changing the status of the span.</summary>
    public RecordException() => DisplayName = DefaultDisplayName;

    /// <summary>The exception to record. An empty value records nothing.</summary>
    [RequiredArgument]
    [Description(ExceptionDescription)]
    public InArgument<Exception>? Exception { get; set; }

    /// <summary>Gives the span the status Error.</summary>
    [Description(SetErrorStatusDescription)]
    public InArgument<bool>? SetErrorStatus { get; set; }

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Requests the event. It never fails the job.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        if (CustomSpans.DispatcherFor(context) is { } dispatcher && Exception?.Get(context) is { } error)
            dispatcher.RequestSpan(this, context.ActivityInstanceId, new() { Error = error, Failed = SetErrorStatus?.Get(context) == true });
    }
}
