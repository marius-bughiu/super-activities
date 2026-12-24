using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Super.Extensions;

/// <summary>
/// The place of one run in a distributed trace. Every snapshot of the run's identity shares it.
/// The trace cannot change after a span or a request to another system has used its ID.
/// </summary>
internal sealed class RunTrace
{
    private string? _traceId, _spanId;
    private bool _used;

    // Parallel branches of coded workflows can ask for the first time together. All must get the same ID.
    internal string TraceId =>
        LazyInitializer.EnsureInitialized(ref _traceId, static () => ActivityTraceId.CreateRandom().ToHexString());
    /// <summary>The span of the job, or of this segment of it if the job was suspended.</summary>
    internal string SpanId =>
        LazyInitializer.EnsureInitialized(ref _spanId, static () => ActivitySpanId.CreateRandom().ToHexString());
    /// <summary>Position among the tracked parts of a workflow that was suspended, starting at one.</summary>
    internal int Segment { get; private set; } = 1;
    /// <summary>The span of the segment that saved the workflow.</summary>
    internal TraceContext? Previous { get; private set; }
    internal byte Flags { get; private set; } = TraceContext.SampledFlag | TraceContext.RandomFlag;
    internal bool Sampled => (Flags & TraceContext.SampledFlag) != 0;
    /// <summary>The caller's span that the job continues.</summary>
    internal TraceContext? Parent { get; private set; }
    /// <summary>A caller's span that became known too late to continue its trace.</summary>
    internal TraceContext? Late { get; private set; }

    /// <summary>Called once, when the run binds. Without a caller or a job the trace ID stays random.</summary>
    /// <param name="caller">The caller's span, if known.</param>
    /// <param name="job">The job key, if the settings allow it as the trace ID.</param>
    internal void Bind(TraceContext? caller, Guid? job)
    {
        // A resumed segment continues the trace that the first one chose.
        if (Previous != null && caller?.TraceId != TraceId)
        {
            Late = caller;
            return;
        }
        if (_used) Late = caller;
        else if (caller != null)
        {
            Parent = caller;
            _traceId = caller.TraceId;
            Flags = caller.Flags;
        }
        else if (job != null)
        {
            // GUID text preserves the displayed order. Guid.ToByteArray would reorder several fields.
            _traceId = job.Value.ToString("N");
            // Nothing says how the platform creates its keys, so they are not declared as random.
            Flags = TraceContext.SampledFlag;
        }
    }

    /// <summary>
    /// Give the segment an ID that another host can compute from the same values. One job can run several
    /// workflow instances, so the job key and the ordinal alone would repeat.
    /// </summary>
    internal void Identify(Guid? job, Guid workflow)
    {
        if (_used) return;
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes($"{job:D}/{workflow:D}/{Segment}"));
        _spanId = Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    /// <summary>The next segment after the one that saved this state.</summary>
    internal void Resume(SavedSegment saved)
    {
        Segment = saved.Ordinal + 1;
        if (saved.Span is not { } previous) return;
        Previous = previous;
        Parent = saved.Caller;
        _traceId = previous.TraceId;
        Flags = previous.Flags;
    }

    internal SavedSegment Save()
    {
        Use();
        return new(Segment, new(TraceId, SpanId, Flags, null), Parent);
    }

    /// <summary>Keep the ID from now on. A backend joins the spans of a trace by it.</summary>
    internal RunTrace Use()
    {
        _used = true;
        return this;
    }

    /// <summary>The context to pass on. Name the job span only if a sink will send it.</summary>
    internal TraceContext Current(bool recorded)
    {
        Use();
        return !recorded && Parent != null ? Parent : new(TraceId, SpanId, Flags, Parent?.TraceState);
    }
}

/// <summary>What a persisted workflow keeps about its trace. The saved form holds one number and text only.</summary>
/// <param name="Ordinal">Position of the segment that saved the workflow.</param>
/// <param name="Span">Its span. Null in a workflow that an earlier version of Super saved.</param>
/// <param name="Caller">The caller's span that the job continues.</param>
internal sealed record SavedSegment(int Ordinal, TraceContext? Span, TraceContext? Caller)
{
    /// <summary>The open activities, if a sink takes spans, with the filtered names that the workflow asked for.</summary>
    internal string? OpenSpans { get; init; }
}
