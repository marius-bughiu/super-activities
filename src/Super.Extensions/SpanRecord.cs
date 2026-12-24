namespace Super.Extensions;

// Sinks that export traces share one tree per run, so an activity has the same
// IDs at every destination. A published exporter can run with a newer Extensions,
// so follow docs/versioning.md for changes.
internal interface ISpanSink : IWorkflowEventExtension
{
    /// <summary>False while the sink is off. Read when the run binds its extensions.</summary>
    bool AcceptsSpans { get; }

    /// <summary>One finished span on the workflow thread. Its parent has been or will be sent too.</summary>
    void OnSpan(SpanRecord span);

    /// <summary>The run has no more spans. Wait for delivery within the sink's own budget.</summary>
    void FlushSpans();

    // Schedule records give the exact parent. Fault records give the exception type.
    WorkflowEvents IWorkflowEventExtension.Subscriptions =>
        AcceptsSpans ? WorkflowEvents.Hierarchy | WorkflowEvents.Faults : WorkflowEvents.None;
}

/// <summary>
/// A finished span with its final parent. Text is already filtered by the run's redaction policy.
/// </summary>
internal sealed record SpanRecord(RunContext Run, string SpanId, string? ParentSpanId, string Name, DateTime Start, DateTime End)
{
    /// <summary>
    /// The run as the first exported span described it. A host can report activities before Super Initialize
    /// supplies the job, and the service that a trace belongs to cannot change its ID after that.
    /// </summary>
    internal RunContext Origin { get; init; } = Run;

    /// <summary>The same for all spans of the run. See <see cref="RunTrace"/> for its origin.</summary>
    internal string TraceId => Run.TraceId;

    /// <summary>What the span describes. The job is a server and an ordinary activity is internal.</summary>
    internal SpanKind Kind { get; init; }

    /// <summary>What the workflow recorded on this span, in this order.</summary>
    internal IReadOnlyList<SpanEvent> Events { get; init; } = [];

    /// <summary>An activity that processes queue items whose producers are in <see cref="Links"/>.</summary>
    internal bool IsConsumer { get; init; }

    /// <summary>Related spans of other traces, and the job span of the previous segment.</summary>
    internal IReadOnlyList<SpanLink> Links { get; init; } = [];

    /// <summary>The span of the job, or of one segment of it. Its parent, if any, is a span of the caller. Every other span is one activity instance.</summary>
    internal bool IsJob { get; init; }

    /// <summary>
    /// A faulted activity, a job that ended by an unhandled fault, an abort or a termination, or a span that the
    /// workflow marked as failed.
    /// </summary>
    internal bool Failed { get; init; }

    /// <summary>The fault that started at this activity, whether or not a handler recovered later.</summary>
    internal SpanFault? Fault { get; init; }

    /// <summary>
    /// String, Boolean, integer and floating-point values. Super uses <see cref="TelemetryConventions"/> names. The
    /// others come from the workflow.
    /// </summary>
    internal IReadOnlyList<KeyValuePair<string, object>> Attributes { get; init; } = [];

    /// <summary>Filtered argument values by name. Export them only if the destination opted in.</summary>
    internal IReadOnlyDictionary<string, object?>? Arguments { get; init; }
}

/// <param name="Context">The span at the other end of the link.</param>
/// <param name="Destination">Filtered name of the queue.</param>
/// <param name="MessageId">Filtered ID of the queue item. Absent if the consumer span has it.</param>
internal sealed record SpanLink(TraceContext Context, string? Destination = null, string? MessageId = null);

/// <param name="Type">Fully qualified exception class.</param>
/// <param name="Kind">Business or System.</param>
/// <param name="Time">UTC time of the first propagation.</param>
/// <param name="Handled">Null if the span left before a handler decided.</param>
/// <param name="Message">Filtered text that can still be sensitive. Export it only if the destination opted in.</param>
internal sealed record SpanFault(string Type, FaultKind Kind, DateTime Time, bool? Handled = null, string? Message = null);
