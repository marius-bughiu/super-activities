using System.Collections.ObjectModel;

namespace Super.Extensions;

/// <summary>One formatted, redacted event. Only strings and the optional original UTC time cross the queue.</summary>
public sealed class SinkEvent
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    /// <summary>
    /// Snapshot the caller's final string values. Finish formatting and applying the run's privacy
    /// rules before construction. Neither the source collection nor workflow objects are retained.
    /// </summary>
    public SinkEvent(string name, IReadOnlyDictionary<string, string>? properties = null, DateTime? eventTime = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("An event name is required.", nameof(name));
        if (eventTime is { Kind: not DateTimeKind.Utc })
            throw new ArgumentException("Supply an original UTC timestamp.", nameof(eventTime));
        Name = name;
        Properties = properties is not { Count: > 0 } ? Empty :
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(properties, StringComparer.Ordinal));
        EventTime = eventTime;
    }

    /// <summary>The event name chosen by the producer.</summary>
    public string Name { get; }
    /// <summary>Immutable, case-sensitive dimensions.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; }
    /// <summary>Original UTC timestamp, if supplied.</summary>
    public DateTime? EventTime { get; }
}

/// <summary>A destination for ordered batches. Use one instance per <c>SinkPipeline</c>.</summary>
public interface ISink
{
    /// <summary>
    /// Export one immutable batch on the worker. Calls never overlap. Throw to retry the entire
    /// batch, or set MaxRetries to zero if replay could duplicate partially accepted events.
    /// Observe cancellation when shutdown has exhausted its deadline.
    /// </summary>
    ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken);
}
