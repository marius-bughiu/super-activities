using System.Activities.Tracking;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>One dispatcher, one sequential stream of tracking records. Never retain activity objects.</summary>
internal sealed class ActivityTimings
{
    internal const int Capacity = 4096;
    private readonly Dictionary<string, DateTime> _starts = new(StringComparer.Ordinal);
    private bool _warned;

    internal int Count => _starts.Count;
    internal void Clear() => _starts.Clear();

    internal TimeSpan? Observe(string instanceId, string state, DateTime time)
    {
        if (state == ActivityStates.Executing)
        {
            if (_starts.Count < Capacity) _starts.TryAdd(instanceId, time);
            else if (!_warned && !_starts.ContainsKey(instanceId))
            {
                _warned = true;
                RunHealth.Warn("SUPER-D010", $"Super reached {Capacity} active activity start times. " +
                    "New activities have no duration until a slot is available.", TraceEventType.Warning);
            }
        }
        else if (state is ActivityStates.Closed or ActivityStates.Faulted or ActivityStates.Canceled &&
            _starts.Remove(instanceId, out var start) && time >= start)
        {
            return time - start;
        }
        return null;
    }
}
