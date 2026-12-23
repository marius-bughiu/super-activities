namespace Super.Extensions;

// Sinks that export traces share one tree per run, so an activity has the same
// IDs at every destination. Internal until a second exporter has used it. A published
// exporter can run with a newer Extensions, so follow docs/versioning.md for changes.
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
    /// supplies the job, and neither a trace nor the service that it belongs to can change its ID after that.
    /// </summary>
    internal RunContext Origin { get; init; } = Run;

    internal string TraceId => Origin.TraceId;

    /// <summary>The span of the whole job. Every other span is one activity instance.</summary>
    internal bool IsJob { get; init; }

    /// <summary>A faulted activity, or a job that ended by an unhandled fault, an abort or a termination.</summary>
    internal bool Failed { get; init; }

    /// <summary>The fault that started at this activity, whether or not a handler recovered later.</summary>
    internal SpanFault? Fault { get; init; }

    /// <summary>String and Boolean values under <see cref="TelemetryConventions"/> names.</summary>
    internal IReadOnlyList<KeyValuePair<string, object>> Attributes { get; init; } = [];

    /// <summary>Filtered argument values by name. Export them only if the destination opted in.</summary>
    internal IReadOnlyDictionary<string, object?>? Arguments { get; init; }
}

/// <param name="Type">Fully qualified exception class.</param>
/// <param name="Kind">Business or System.</param>
/// <param name="Time">UTC time of the first propagation.</param>
/// <param name="Handled">Null if the span left before a handler decided.</param>
/// <param name="Message">Filtered text that can still be sensitive. Export it only if the destination opted in.</param>
internal sealed record SpanFault(string Type, FaultKind Kind, DateTime Time, bool? Handled = null, string? Message = null);
