using System.Runtime.Serialization;

namespace Super.Extensions;

/// <summary>
/// Live counts of terminal activity records submitted to one dispatcher's selection policy.
/// Multiple sink submissions for one activity share a decision. Delivery failures are reported
/// separately by each <see cref="SinkPipeline"/>. Reload starts a new dispatcher.
/// </summary>
[DataContract]
public sealed class ActivityVolumeStatistics
{
    internal ActivityVolumeStatistics() { }
    internal ActivityVolumeStatistics Snapshot() => (ActivityVolumeStatistics)MemberwiseClone();

    [DataMember]
    internal long Selections, Filters, Samples, Limits, Overflows, Partials, Discards;
    [DataMember]
    internal volatile bool UsedFallback;

    /// <summary>Selected for admission to each destination's queue, before queue drops.</summary>
    public long Selected => Interlocked.Read(ref Selections);
    /// <summary>Excluded by level, type, depth, duration or invalid policy.</summary>
    public long Filtered => Interlocked.Read(ref Filters);
    /// <summary>Omitted by successful-run sampling.</summary>
    public long SampledOut => Interlocked.Read(ref Samples);
    /// <summary>Rejected by the per-job or per-minute limit.</summary>
    public long Limited => Interlocked.Read(ref Limits);
    /// <summary>Omitted by the fallback decision after exceeding buffer capacity.</summary>
    public long OverflowDropped => Interlocked.Read(ref Overflows);
    /// <summary>Pending records discarded when the run's configuration changed or failed.</summary>
    public long Discarded => Interlocked.Read(ref Discards);
    /// <summary>Number of nonempty batches released before the final decision.</summary>
    public long PartialFlushes => Interlocked.Read(ref Partials);
    /// <summary>Whether the dispatcher exceeded the event or byte budget at least once.</summary>
    public bool Fallback => UsedFallback;
}
