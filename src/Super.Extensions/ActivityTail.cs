namespace Super.Extensions;

/// <summary>One run's serial stream of redacted snapshots. Decide once before fan-out to sinks.</summary>
internal sealed class ActivityTail<T> where T : class
{
    private readonly record struct Entry(T Item, bool Required, TimeSpan? Duration);
    private enum Selection { All, Successful, Overflow }

    private VolumePolicy _policy;
    private readonly ActivityVolumeStatistics _stats;
    private readonly Action<T> _emit;
    private readonly Func<long> _clock;
    private readonly int _roll;
    private readonly long _start;
    private long _lastFlush, _window;
    private int _inWindow, _required;
    private bool _keep, _finished;
    private List<Entry>? _buffer;

    internal ActivityTail(VolumePolicy policy, Action<T> emit, Func<long>? clock = null, Func<int>? roll = null,
        ActivityVolumeStatistics? statistics = null)
    {
        _policy = policy;
        _stats = statistics ?? new();
        _emit = emit;
        _clock = clock ?? (() => Environment.TickCount64);
        _start = _lastFlush = _clock();
        _roll = roll?.Invoke() ?? Random.Shared.Next(100);
    }

    internal long Selected => _stats.Selected;
    internal long SampledOut => _stats.SampledOut;
    internal long Limited => _stats.Limited;
    internal long OverflowDropped => _stats.OverflowDropped;
    internal long PartialFlushes => _stats.PartialFlushes;
    internal long BufferedBytes { get; private set; }
    internal int BufferedCount => _buffer?.Count ?? 0;
    internal bool Fallback { get; private set; }

    internal void KeepRun() => _keep = true;

    internal void Add(T item, long bytes, bool root, bool faulted, TimeSpan? duration)
    {
        if (_finished || _policy.Invalid) return;
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        long now = _clock();
        bool required = root || faulted;
        if (!_policy.Immediate && !Fallback)
        {
            // Check the interval on arrivals, without a timer retaining the workflow when it goes idle.
            if (now - _lastFlush >= _policy.FlushIntervalMs) PartialFlush(now, required ? 1 : 0);
            if (BufferedCount < _policy.BufferEvents && bytes <= _policy.BufferBytes - BufferedBytes)
            {
                (_buffer ??= new()).Add(new(item, required, duration));
                BufferedBytes += bytes;
                if (required) _required++;
                return;
            }

            // Never retain the item that crossed the limit. Use a single run-wide decision
            // for the pending prefix, this item and the rest of the run until a fault promotes it.
            Fallback = _stats.UsedFallback = true;
            Drain(KeepFallback ? Selection.All : Selection.Overflow, now, reserve: required ? 1 : 0);
        }

        if (Fallback && !required && !KeepFallback) Interlocked.Increment(ref _stats.Overflows);
        else Select(item, now, reserve: 0);
    }

    // A second destination can push the same activity over the byte limit. Reuse
    // its original decision, including for submissions after the switch to fallback.
    internal void Extend(long bytes)
    {
        if (_buffer == null) return;
        if (bytes <= _policy.BufferBytes - BufferedBytes) BufferedBytes += bytes;
        else
        {
            Fallback = _stats.UsedFallback = true;
            Drain(KeepFallback ? Selection.All : Selection.Overflow, _clock());
        }
    }

    private bool KeepFallback => _keep || _roll < _policy.FallbackPercent;

    // The unfinished items are what the run left open. They follow the complete ones and never
    // enter the buffer, so they cannot push out any of them.
    internal void Complete(bool failed, TimeSpan? elapsed, IReadOnlyList<(T Item, bool Root)>? unfinished = null)
    {
        if (_finished) return;
        _finished = true;
        bool slow = _policy.SlowRunMs > 0 && elapsed >= TimeSpan.FromMilliseconds(_policy.SlowRunMs);
        bool all = failed || _keep || slow || _roll < _policy.SuccessPercent;
        long now = _clock();
        Drain(all ? Selection.All : Selection.Successful, now);
        if (unfinished == null) return;
        foreach (var (item, root) in unfinished)
        {
            if (all || root) Select(item, now, reserve: 0);
            else Interlocked.Increment(ref _stats.Samples);
        }
    }

    internal void PartialFlush() => PartialFlush(_clock());

    private void PartialFlush(long now, int reserve = 0)
    {
        _lastFlush = now;
        if (_buffer == null) return;
        Interlocked.Increment(ref _stats.Partials);
        Drain(Selection.All, now, reserve);
    }

    internal void Discard()
    {
        _finished = true;
        Interlocked.Add(ref _stats.Discards, BufferedCount);
        Clear();
    }

    internal void Rebind(VolumePolicy policy)
    {
        // Keep the run's random draw, failures and limits across configuration retries.
        _policy = policy;
        _finished = false;
        Fallback = false;
    }

    private void Clear()
    {
        _buffer = null;
        BufferedBytes = 0;
        _required = 0;
    }

    private void Drain(Selection selection, long now, int reserve = 0)
    {
        if (_buffer is not { } batch) return;
        reserve += _required;
        Clear();
        var winners = selection == Selection.Successful && _policy.Slowest > 0 ? Slowest(batch) : null;
        for (int i = 0; i < batch.Count; i++)
        {
            var entry = batch[i];
            // Reserve capacity for known roots and faults without reordering the stream.
            if (entry.Required)
            {
                reserve--;
                Select(entry.Item, now, reserve: 0);
            }
            else if (selection == Selection.All || winners?.Contains(i) == true)
                Select(entry.Item, now, reserve);
            else if (selection == Selection.Overflow) Interlocked.Increment(ref _stats.Overflows);
            else Interlocked.Increment(ref _stats.Samples);
        }
    }

    private HashSet<int> Slowest(List<Entry> batch)
    {
        // Bound ranking storage by N. Evict the latest occurrence first when durations tie.
        var top = new PriorityQueue<int, (long Ticks, int ReverseOrder)>();
        for (int i = 0; i < batch.Count; i++)
        {
            var entry = batch[i];
            if (entry.Required || entry.Duration is not { Ticks: >= 0 } duration) continue;
            if (top.Count < _policy.Slowest) top.Enqueue(i, (duration.Ticks, -i));
            else top.EnqueueDequeue(i, (duration.Ticks, -i));
        }
        return top.UnorderedItems.Select(pair => pair.Element).ToHashSet();
    }

    private void Select(T item, long now, int reserve)
    {
        // Charge at selection time, in fixed minutes relative to this run's monotonic start.
        // Partial flushes and fallback share both budgets. Each selected item costs one slot
        // regardless of the number of destinations or subsequent queue drops.
        long window = (now - _start) / 60_000;
        if (window != _window)
        {
            _window = window;
            _inWindow = 0;
        }
        if (Selected + reserve >= _policy.PerJob || _inWindow + reserve >= _policy.PerMinute)
        {
            Interlocked.Increment(ref _stats.Limits);
            return;
        }
        Interlocked.Increment(ref _stats.Selections);
        _inWindow++;
        _emit(item);
    }
}
