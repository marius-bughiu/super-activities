namespace Super.Extensions;

/// <summary>Outcome of a single <see cref="SinkPipeline.EnqueueAndFlush(SinkEvent)"/> request.</summary>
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
    /// <summary>
    /// Stable, non-sensitive label for per-run delivery counts. Pipelines with the same label
    /// share counts within a run. Use up to 64 ASCII letters, digits, dots, underscores or
    /// hyphens, beginning with a letter. Defaults to the simple sink type name when valid.
    /// </summary>
    public string? DiagnosticName { get; init; }
    /// <summary>Maximum queued events in addition to the one batch in flight. Defaults to one 4096-event tail.</summary>
    public int Capacity { get; init; } = VolumePolicy.DefaultBufferEvents;
    /// <summary>Places beyond <see cref="Capacity"/> for events that a full queue must still take.</summary>
    internal int Reserved { get; init; }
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
        if (DiagnosticName != null && !ValidName(DiagnosticName))
            throw new ArgumentException("Supply a short sink label starting with an ASCII letter.", nameof(DiagnosticName));
        if (Capacity < 1) throw new ArgumentOutOfRangeException(nameof(Capacity));
        if (BatchSize is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(BatchSize));
        if (MaxRetries is < 0 or > 10) throw new ArgumentOutOfRangeException(nameof(MaxRetries));
        if (BatchDelay.TotalMilliseconds is < 0 or > 30000) throw new ArgumentOutOfRangeException(nameof(BatchDelay));
        if (RetryDelay.TotalMilliseconds is < 1 or > 30000) throw new ArgumentOutOfRangeException(nameof(RetryDelay));
        if (DrainTimeout.TotalMilliseconds is < 1 or > 60000) throw new ArgumentOutOfRangeException(nameof(DrainTimeout));
    }

    internal static string DefaultName(ISink sink)
    {
        string name = sink.GetType().Name;
        int arity = name.IndexOf('`');
        if (arity >= 0) name = name[..arity];
        return ValidName(name) ? name : "Sink";
    }

    internal static bool ValidName(string? name)
    {
        static bool Letter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
        if (name == null || name.Length is < 1 or > 64 || !Letter(name[0])) return false;
        foreach (char c in name)
            if (!Letter(c) && c is not (>= '0' and <= '9' or '.' or '_' or '-')) return false;
        return true;
    }
}
