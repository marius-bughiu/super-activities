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

    /// <summary>Most recent explicit connectivity check for this binding, or null until checked.</summary>
    [DataMember]
    public ConnectivityResult? Connectivity { get; internal init; }
}

internal sealed class SinkDiagnostics
{
    private readonly Dictionary<string, Counters> _sinks = new(StringComparer.Ordinal);

    internal Counters Register(string name)
    {
        lock (_sinks)
        {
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
        private long _accepted, _exported, _dropped, _failed;
        private int _reportedDeferredDrop;
        internal volatile CheckSlot? Check;

        internal void Accept() => Interlocked.Increment(ref _accepted);
        internal void Drop() => Interlocked.Increment(ref _dropped);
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
                { Connectivity = Check?.Result };
        }
    }
}
