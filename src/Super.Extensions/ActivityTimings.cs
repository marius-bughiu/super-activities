using System.Activities.Tracking;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>One dispatcher, one sequential stream of tracking records. Never retain activity objects.</summary>
internal sealed class ActivityTimings
{
    internal const int Capacity = 4096;
    private readonly Dictionary<string, DateTime> _starts = new(StringComparer.Ordinal);
    private bool _warned;
    // True while every activity that is still running has a start here.
    private bool _complete;

    internal int Count => _starts.Count;

    internal void Clear()
    {
        _starts.Clear();
        _complete = false;
    }

    /// <summary>The workflow's root starts now, so no earlier start is missing.</summary>
    internal void Begin() => _complete = true;

    /// <summary>A start may have been missed. From now on nothing can show that an activity never ran.</summary>
    internal void LoseStarts() => _complete = false;

    // CoreWF also reports Canceled or Faulted for an activity that it scheduled and never ran,
    // for example after a sibling failed or while evaluating its inputs.
    internal bool NeverRan(string instanceId, string state) =>
        state is ActivityStates.Canceled or ActivityStates.Faulted && NotStarted(instanceId);

    /// <summary>Whether an activity without a terminal record is known to be waiting for its start.</summary>
    internal bool NotStarted(string? instanceId) =>
        _complete && (instanceId == null || !_starts.ContainsKey(instanceId));

    internal TimeSpan? Observe(string instanceId, string state, DateTime time)
    {
        if (state == ActivityStates.Executing)
        {
            if (_starts.Count < Capacity) _starts.TryAdd(instanceId, time);
            else if (!_starts.ContainsKey(instanceId))
            {
                LoseStarts();
                if (!_warned)
                    RunHealth.Warn("SUPER-D010", $"Super reached {Capacity} active activity start times. " +
                        "New activities have no duration until a slot is available.", TraceEventType.Warning);
                _warned = true;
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
