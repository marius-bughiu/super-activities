using System.Runtime.Serialization;

namespace Super.Extensions;

/// <summary>Delivery counts for one sink name at a point in the current workflow run.</summary>
/// <param name="Name">The diagnostic name shared by the pipelines contributing to these counts.</param>
/// <param name="Accepted">Events admitted to the queue, including pending events.</param>
/// <param name="Exported">Events in batches for which the sink reported success.</param>
/// <param name="Dropped">Events rejected by the final redaction check, a full queue or shutdown.</param>
/// <param name="Failed">Events in batches that failed after retry or cancellation.</param>
[DataContract]
public sealed record SuperSinkStatus(
    [property: DataMember] string Name,
    [property: DataMember] long Accepted,
    [property: DataMember] long Exported,
    [property: DataMember] long Dropped,
    [property: DataMember] long Failed)
{
    /// <summary>Admitted events still queued or in flight at the time of this snapshot.</summary>
    public long Pending => Accepted - Exported - Failed;

    /// <summary>
    /// Names, keys and values that arrived shortened because they were too long for the destination or for the
    /// project's limit on values. Zero for a sink that does not count them.
    /// </summary>
    [DataMember]
    public long Truncated { get; internal init; }

    /// <summary>Most recent explicit connectivity check for this binding, or null until checked.</summary>
    [DataMember]
    public ConnectivityResult? Connectivity { get; internal init; }
}

internal sealed class SinkDiagnostics
{
    // Long enough for a request that is under way, short enough for a job that saves its state often.
    private static readonly TimeSpan CheckpointLimit = TimeSpan.FromSeconds(2);
    private readonly Dictionary<string, Counters> _sinks = new(StringComparer.Ordinal);
    private readonly HashSet<SinkPipeline> _pipelines = new();

    /// <param name="name">The sink's diagnostic name.</param>
    /// <param name="pipeline">The queue that is about to receive an event of this run.</param>
    internal Counters Register(string name, SinkPipeline? pipeline = null)
    {
        lock (_sinks)
        {
            if (pipeline != null) _pipelines.Add(pipeline);
            if (!_sinks.TryGetValue(name, out var counters))
                _sinks.Add(name, counters = new());
            return counters;
        }
    }

    internal IReadOnlyList<SuperSinkStatus> Snapshot()
    {
        lock (_sinks)
            return Array.AsReadOnly(_sinks.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value.Snapshot(pair.Key)).ToArray());
    }

    /// <summary>Ask all queues of the run to send now, without waiting. Returns how many events each has to send.</summary>
    internal (SinkPipeline Pipeline, long Through)[] BeginFlush()
    {
        SinkPipeline[] pipelines;
        lock (_sinks) pipelines = _pipelines.ToArray();
        long start = Environment.TickCount64;
        return Array.ConvertAll(pipelines, pipeline => (pipeline, pipeline.BeginFlush(start)));
    }

    /// <summary>
    /// Wait until all queues of the run are empty, each for its drain timeout at most. Nothing is closed, because
    /// a queue can belong to the host or to other runs.
    /// </summary>
    internal void Flush()
    {
        foreach (var (pipeline, _) in BeginFlush()) pipeline.Flush();
    }

    /// <summary>
    /// Give the run's events a chance to leave before the host saves the workflow. The waits overlap. Events
    /// that need longer stay in their queue, and the final flush reports what it cannot send.
    /// </summary>
    internal void Drain(TimeSpan limit)
    {
        if (limit > CheckpointLimit) limit = CheckpointLimit;
        long until = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        foreach (var (pipeline, through) in BeginFlush()) pipeline.AwaitCheckpoint(through, until);
    }

    /// <summary>
    /// Wait until the events of the run have left its queues, so that the counters are final. The waits overlap.
    /// Each sink has its own drain timeout, and a wait that follows gets only the rest of it.
    /// </summary>
    /// <param name="sent">Whether it is enough that the sinks have sent the events. Some destinations confirm them later.</param>
    internal void Settle(bool sent = false)
    {
        // The last events follow. A sink that is stuck must not use up the time that an unload has for them.
        if (SinkPipeline.Remaining is { } left) SinkPipeline.RunWithin(left / 2, Wait);
        else Wait();

        void Wait()
        {
            long start = Environment.TickCount64;
            foreach (var (pipeline, through) in BeginFlush()) pipeline.Settle(through, start, sent);
        }
    }

    internal void ResetChecks()
    {
        lock (_sinks)
            foreach (var sink in _sinks.Values) sink.Check = null;
    }

    // Install a new result slot when the address or binding changes. Late
    // replies can update only their old slot, never the active destination.
    internal sealed class CheckSlot
    {
        internal volatile ConnectivityResult? Result;
    }

    // A worker can outlive a workflow. Each submission carries just these numbers,
    // with no reference back to the registry, settings, logger or Robot.
    internal sealed class Counters
    {
        private long _accepted, _exported, _dropped, _failed, _truncated;
        private int _reportedDeferredDrop;
        internal volatile CheckSlot? Check;

        internal void Accept() => Interlocked.Increment(ref _accepted);
        internal void Drop() => Interlocked.Increment(ref _dropped);
        internal void Truncate(int fields) => Interlocked.Add(ref _truncated, fields);
        internal bool FirstDeferredDrop() => Interlocked.Exchange(ref _reportedDeferredDrop, 1) == 0;

        internal void Complete(bool exported)
        {
            if (exported) Interlocked.Increment(ref _exported);
            else Interlocked.Increment(ref _failed);
        }

        internal SuperSinkStatus Snapshot(string name)
        {
            // Read admissions last so a concurrent export cannot make Pending negative.
            long exported = Interlocked.Read(ref _exported);
            long failed = Interlocked.Read(ref _failed);
            return new(name, Interlocked.Read(ref _accepted), exported, Interlocked.Read(ref _dropped), failed)
                { Connectivity = Check?.Result, Truncated = Interlocked.Read(ref _truncated) };
        }
    }
}
