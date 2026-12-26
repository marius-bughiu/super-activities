using System.Globalization;
using System.Text;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>One metric with its fixed properties. The bounds are the upper limits of the buckets of a histogram.</summary>
internal sealed record Instrument(string Name, MetricKind Kind, string? Unit, string? Description, double[] Bounds)
{
    // Every bucket is one more series in Prometheus, and Splunk drops a histogram with more than 31 limits.
    // The steps follow the advice of the semantic conventions for durations from milliseconds to hours.
    internal static readonly double[] Steps = [0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 300, 1800, 7200];
    internal static readonly double[] Runs = [1, 5, 10, 30, 60, 120, 300, 600, 1200, 1800, 3600, 7200, 14400, 28800, 86400];
    // The default of the OpenTelemetry SDKs.
    private static readonly double[] Values = [0, 5, 10, 25, 50, 75, 100, 250, 500, 750, 1000, 2500, 5000, 7500, 10000];

    internal Totals NewTotals() => new(Kind == MetricKind.Histogram ? Bounds.Length + 1 : 0);

    internal static Instrument Custom(Measurement value) =>
        new(value.Name, value.Kind, value.Unit, null, value.Unit == "s" ? Steps : Values);
}

/// <summary>The values of one series over a time.</summary>
internal sealed class Totals(int buckets)
{
    internal long Count { get; private set; }
    internal double Sum { get; private set; }
    internal double Last { get; private set; }
    internal double Min { get; private set; } = double.PositiveInfinity;
    internal double Max { get; private set; } = double.NegativeInfinity;
    internal long[] Buckets { get; } = new long[buckets];

    internal void Add(double value, double[] bounds)
    {
        Count++;
        Sum += value;
        Last = value;
        Min = Math.Min(Min, value);
        Max = Math.Max(Max, value);
        if (Buckets.Length == 0) return;
        // A limit belongs to the bucket below it.
        int index = Array.BinarySearch(bounds, value);
        Buckets[index < 0 ? ~index : index]++;
    }

    internal void Add(Totals other)
    {
        if (other.Count == 0) return;
        Count += other.Count;
        Sum += other.Sum;
        Last = other.Last;
        Min = Math.Min(Min, other.Min);
        Max = Math.Max(Max, other.Max);
        for (int i = 0; i < Buckets.Length; i++) Buckets[i] += other.Buckets[i];
    }

    internal Totals Copy()
    {
        var copy = new Totals(Buckets.Length);
        copy.Add(this);
        return copy;
    }

    /// <summary>What was added after an earlier copy. The extremes stay those of the whole time.</summary>
    internal Totals Since(Totals earlier)
    {
        var rest = Copy();
        rest.Count -= earlier.Count;
        rest.Sum -= earlier.Sum;
        for (int i = 0; i < Buckets.Length; i++) rest.Buckets[i] -= earlier.Buckets[i];
        return rest;
    }
}

/// <summary>
/// One combination of attributes. The run adds values under its lock. The worker of the pipeline, which sends one export
/// after another, notes what arrived.
/// </summary>
/// <param name="attributes">Sorted by name.</param>
/// <param name="instrument">The metric.</param>
/// <param name="custom">Whether the attributes contain text of the workflow.</param>
/// <param name="changed">Texts in the attributes that can have a part of an unknown credential.</param>
internal sealed class MetricSeries(KeyValuePair<string, object>[] attributes, Instrument instrument, bool custom, string[] changed)
{
    private volatile Totals? _delivered;
    private int _open;

    internal KeyValuePair<string, object>[] Attributes { get; } = attributes;
    internal bool Custom { get; } = custom;
    internal string[] Changed { get; } = changed;
    /// <summary>What was added since the last export.</summary>
    internal Totals Pending { get; set; } = instrument.NewTotals();
    /// <summary>Everything that was exported, for a gauge and the cumulative temporality.</summary>
    internal Totals? Total { get; set; }

    /// <summary>The time of the zero that begins a cumulative series. Only the worker changes it later.</summary>
    internal DateTime Start { get; set; }
    /// <summary>For the worker. The zero left, and the backend may have it.</summary>
    internal bool Tried { get; set; }
    /// <summary>For the worker. The backend has the zero.</summary>
    internal bool Started { get; set; }

    internal bool HasNews => Pending.Count > 0 || Total != null && Total.Count != (_delivered?.Count ?? 0);

    /// <summary>What no request delivered. An export without a result yet counts as delivered, because twice would be wrong.</summary>
    internal Totals Rest()
    {
        var rest = instrument.NewTotals();
        if (Total != null && Volatile.Read(ref _open) == 0) rest.Add(_delivered is { } earlier ? Total.Since(earlier) : Total);
        rest.Add(Pending);
        return rest;
    }

    internal void Open() => Interlocked.Increment(ref _open);

    /// <param name="delivered">What the backend has now, or null if the export failed.</param>
    internal void Close(Totals? delivered)
    {
        if (delivered != null) _delivered = delivered;
        Interlocked.Decrement(ref _open);
    }
}

/// <summary>One series at one time. <paramref name="Start"/> equals <paramref name="End"/> for a point that begins a cumulative series.</summary>
internal sealed record MetricPoint(MetricSeries Series, DateTime Start, DateTime End, Totals Totals)
{
    internal KeyValuePair<string, object>[] Attributes => Series.Attributes;
}

internal sealed record MetricData(Instrument Instrument, IReadOnlyList<MetricPoint> Points);

/// <summary>
/// Adds up the values of one run. Only the number of series takes memory, and it has limits. A value beyond a limit
/// goes to the one overflow series of its metric, so the sum over all series stays correct. The caller locks.
/// </summary>
internal sealed class MetricStore
{
    internal const int MaxInstruments = 64, MaxValues = 100, MaxAttributes = 16;
    private static readonly KeyValuePair<string, object>[] Overflow = [new("otel.metric.overflow", true)];

    private sealed class Stream(Instrument instrument)
    {
        internal Instrument Instrument { get; } = instrument;
        internal Dictionary<string, MetricSeries> Series { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, HashSet<object>> Values { get; } = new(StringComparer.Ordinal);
        internal MetricSeries Overflow { get; } = new(MetricStore.Overflow, instrument, custom: false, []);
    }

    private readonly bool _cumulative;
    private readonly int _maxSeries;
    // The names of OpenTelemetry metrics ignore case.
    private readonly Dictionary<string, Stream> _streams = new(StringComparer.OrdinalIgnoreCase);
    private bool _limited;

    internal MetricStore(bool cumulative, int maxSeries, DateTime start) =>
        (_cumulative, _maxSeries, Exported) = (cumulative, maxSeries, start);

    /// <summary>The end of the last interval.</summary>
    internal DateTime Exported { get; private set; }

    /// <summary>Called once, when the first value goes to an overflow series because of a limit.</summary>
    internal Action? Limited { get; init; }

    /// <summary>False if the name already has another instrument or unit in this run, or if the run has too many names.</summary>
    /// <remarks>The attributes are custom if they contain text of the workflow. See <see cref="MetricSeries.Changed"/>.</remarks>
    internal bool Add(Instrument instrument, double value, KeyValuePair<string, object>[] attributes, bool custom = false,
        IReadOnlyCollection<string>? changed = null)
    {
        if (!_streams.TryGetValue(instrument.Name, out var stream))
        {
            if (_streams.Count == MaxInstruments) return false;
            _streams.Add(instrument.Name, stream = new(instrument));
        }
        if (stream.Instrument.Kind != instrument.Kind || stream.Instrument.Unit != instrument.Unit) return false;
        Find(stream, attributes, custom, changed ?? []).Pending.Add(value, stream.Instrument.Bounds);
        return true;
    }

    private MetricSeries Find(Stream stream, KeyValuePair<string, object>[] attributes, bool custom, IReadOnlyCollection<string> changed)
    {
        Array.Sort(attributes, static (left, right) => string.CompareOrdinal(left.Key, right.Key));
        var key = new StringBuilder();
        foreach (var (name, value) in attributes)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            key.Append(name).Append('\0').Append(value.GetType().Name).Append(text.Length).Append('\0').Append(text);
        }
        if (stream.Series.TryGetValue(key.ToString(), out var series)) return series;
        bool fits = stream.Series.Count < _maxSeries && attributes.Length <= MaxAttributes && attributes.All(pair =>
            !stream.Values.TryGetValue(pair.Key, out var known) || known.Count < MaxValues || known.Contains(pair.Value));
        if (!fits)
        {
            if (!_limited) Limited?.Invoke();
            _limited = true;
            return stream.Overflow;
        }
        foreach (var (name, value) in attributes)
        {
            if (!stream.Values.TryGetValue(name, out var known)) stream.Values.Add(name, known = new());
            known.Add(value);
        }
        series = new(attributes, stream.Instrument, custom,
            changed.Where(text => attributes.Any(pair => text.Equals(pair.Value))).ToArray());
        stream.Series.Add(key.ToString(), series);
        return series;
    }

    /// <summary>
    /// The rules of the run changed. Move what has not arrived to the overflow series wherever the attributes must no longer
    /// leave. If other rules apply since, no attribute of the workflow may.
    /// </summary>
    internal void Protect(Func<string, string> scrub, bool rebound = false)
    {
        foreach (var (name, stream) in _streams.ToArray())
        {
            // Only a metric of the workflow has no description. The names in the others are those of Super.
            bool named = stream.Instrument.Description == null;
            if (named && !IsSafe(name))
            {
                // As in the first filter, nothing of this metric leaves.
                _streams.Remove(name);
                continue;
            }
            foreach (var (key, series) in stream.Series.ToArray())
            {
                if (!series.Custom || !rebound && series.Changed.Length == 0 &&
                    series.Attributes.All(pair => (!named || IsSafe(pair.Key)) && IsSafe(pair.Value))) continue;
                stream.Overflow.Pending.Add(series.Rest());
                stream.Series.Remove(key);
            }
        }

        bool IsSafe(object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            return scrub(text) == text;
        }
    }

    /// <summary>
    /// Every series with news. A cumulative value or a gauge counts as news until a request delivered it, so the next one
    /// repeats what a failed one had. A delta exists only once. Send the result as a <see cref="MetricExport"/>.
    /// </summary>
    internal IReadOnlyList<MetricData> Collect(DateTime now)
    {
        // The clock of the computer can go back, and Prometheus keeps milliseconds. Between two exports there has to be
        // one for the zeros of new series. A series that Protect removed can begin again with the same attributes.
        var last = Exported;
        now = now > last.AddMilliseconds(2) ? now : last.AddMilliseconds(2);
        Exported = now;
        var result = new List<MetricData>();
        foreach (var stream in _streams.Values)
        {
            var points = new List<MetricPoint>();
            foreach (var series in stream.Series.Values.Append(stream.Overflow))
            {
                if (!series.HasNews) continue;
                var added = series.Pending;
                series.Pending = stream.Instrument.NewTotals();
                if (_cumulative || stream.Instrument.Kind == MetricKind.Gauge)
                {
                    if (series.Total == null) series.Start = last.AddMilliseconds(1);
                    (series.Total ??= stream.Instrument.NewTotals()).Add(added);
                    added = series.Total.Copy();
                }
                series.Open();
                points.Add(new(series, last, now, added));
            }
            if (points.Count > 0) result.Add(new(stream.Instrument, points));
        }
        return result;
    }
}
