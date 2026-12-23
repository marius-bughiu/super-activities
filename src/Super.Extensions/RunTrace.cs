using System.Diagnostics;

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
    /// <summary>The span of the whole job.</summary>
    internal string SpanId =>
        LazyInitializer.EnsureInitialized(ref _spanId, static () => ActivitySpanId.CreateRandom().ToHexString());
    internal byte Flags { get; private set; } = TraceContext.SampledFlag | TraceContext.RandomFlag;
    internal bool Sampled => (Flags & TraceContext.SampledFlag) != 0;
    /// <summary>The caller's span that the job continues.</summary>
    internal TraceContext? Parent { get; private set; }
    /// <summary>A caller's span that became known too late to continue its trace.</summary>
    internal TraceContext? Late { get; private set; }

    /// <summary>Called once, when Super Initialize binds the run. Without a caller or a job the ID stays random.</summary>
    internal void Bind(TraceContext? caller, Guid? job)
    {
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
