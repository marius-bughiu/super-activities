namespace Super.Extensions;

/// <summary>
/// A destination for the messages of Log Message activities. A published exporter can run with a newer Extensions, so
/// follow docs/versioning.md for changes to the types in this file.
/// </summary>
internal interface ILogSink : IWorkflowEventExtension
{
    /// <summary>False while the sink sends no messages. Read when the run binds its extensions.</summary>
    bool AcceptsLogs { get; }

    /// <summary>The dispatcher does not read the text of a message below this.</summary>
    LogSeverity MinimumSeverity { get; }

    /// <summary>One message on the workflow thread. Its texts are filtered.</summary>
    void OnLog(WorkflowLog message);

    /// <summary>The run has no more messages. Wait for delivery within the sink's own budget.</summary>
    void FlushLogs();
}

/// <summary>The levels of Log Message with their severity numbers in the OpenTelemetry log data model.</summary>
internal enum LogSeverity
{
    /// <summary>The level is unknown. The data model reads this as Info.</summary>
    Unspecified = 0,
    Trace = 1,
    Info = 9,
    Warn = 13,
    Error = 17,
    Fatal = 21,
}

/// <summary>One message that the workflow logged.</summary>
/// <param name="Run">The run with everything that is known now.</param>
/// <param name="Origin">The run as its first span or message described it. See <see cref="SpanRecord.Origin"/>.</param>
/// <param name="SpanId">The nearest span that is certain to be in the trace. Absent if nobody sends spans.</param>
/// <param name="Time">UTC time at which Log Message ended.</param>
/// <param name="Severity">The level of the activity.</param>
/// <param name="Text">Filtered text, never empty.</param>
/// <param name="Attributes">The activity, under <see cref="TelemetryConventions"/> names.</param>
internal sealed record WorkflowLog(RunContext Run, RunContext Origin, string? SpanId, DateTime Time, LogSeverity Severity,
    string Text, IReadOnlyList<KeyValuePair<string, object>> Attributes);
