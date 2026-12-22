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

/// <summary>A destination for ordered batches. Use one instance per <see cref="SinkPipeline"/>.</summary>
public interface ISink
{
    /// <summary>
    /// Export one immutable batch on the worker. Calls never overlap. Throw to retry the entire
    /// batch, or set MaxRetries to zero if replay could duplicate partially accepted events.
    /// Observe cancellation when shutdown has exhausted its deadline.
    /// </summary>
    ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken);
}

/// <summary>Outcome of a single <see cref="SinkPipeline.EnqueueAndFlush"/> request.</summary>
public enum SinkDrainResult
{
    /// <summary>The queue is full or closing. The event was discarded.</summary>
    Rejected,
    /// <summary>The event was admitted but the caller's wait expired. Delivery may continue.</summary>
    TimedOut,
    /// <summary>The worker finished the batch. The sink may still have reported an export failure.</summary>
    Drained,
}

/// <summary>Limits for a single sink, fixed for the life of its pipeline.</summary>
public sealed class SinkOptions
{
    /// <summary>Maximum queued events in addition to the one batch in flight. Defaults to 512.</summary>
    public int Capacity { get; init; } = 512;
    /// <summary>Maximum events per export, from 1 to 4096. Defaults to 64.</summary>
    public int BatchSize { get; init; } = 64;
    /// <summary>Time to gather a partial batch, up to 30 seconds. A flush bypasses the delay.</summary>
    public TimeSpan BatchDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Extra attempts per failed batch, from 0 to 10. Defaults to two.</summary>
    public int MaxRetries { get; init; } = 2;
    /// <summary>Initial backoff, doubled for each retry and capped at 30 seconds.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Maximum wait per drain. Defaults to two seconds. Allow up to one minute for unattended runs.</summary>
    public TimeSpan DrainTimeout { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Warn the activating run on disposal or shutdown timeout. Disable for senders shared by unrelated jobs.</summary>
    public bool ReportShutdownTimeout { get; init; } = true;

    internal void Validate()
    {
        if (Capacity < 1) throw new ArgumentOutOfRangeException(nameof(Capacity));
        if (BatchSize is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(BatchSize));
        if (MaxRetries is < 0 or > 10) throw new ArgumentOutOfRangeException(nameof(MaxRetries));
        if (BatchDelay.TotalMilliseconds is < 0 or > 30000) throw new ArgumentOutOfRangeException(nameof(BatchDelay));
        if (RetryDelay.TotalMilliseconds is < 1 or > 30000) throw new ArgumentOutOfRangeException(nameof(RetryDelay));
        if (DrainTimeout.TotalMilliseconds is < 1 or > 60000) throw new ArgumentOutOfRangeException(nameof(DrainTimeout));
    }
}
