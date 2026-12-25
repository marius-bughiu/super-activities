using System.Globalization;
using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>
/// The rules by which Prometheus 3.17.0 stores OTLP metrics and answers <c>increase(...[range] anchored)</c>, from
/// write_otlp_handler.go, otlptranslator/prometheusremotewrite and memSeries.appendable in tsdb/head_append.go. The check
/// in tools/integration compares the exporter with the real program.
/// </summary>
internal sealed class PrometheusModel
{
    private const ulong Millisecond = 1_000_000, InfoStep = 150_000, MaxAge = 3_600_000;
    private readonly Dictionary<string, List<(ulong Time, double Value)>> _series = new(StringComparer.Ordinal);
    private ulong _newest;

    /// <summary>Store the metrics of these requests. One that Prometheus would refuse fails the test.</summary>
    internal PrometheusModel(IEnumerable<Receiver.Request> requests)
    {
        foreach (var request in requests.Where(Receiver.IsMetrics)) Assert.Null(Store(request.Body));
    }

    internal PrometheusModel() { }

    /// <summary>One sample that does not fit rolls back the whole request. The result says why.</summary>
    internal string? Store(byte[] request)
    {
        var points = ReceivedPoint.Read(request).ToArray();
        var samples = new List<(string Series, ulong Time, double Value)>();
        foreach (var point in points)
        {
            // It drops delta values without an experimental flag.
            Assert.True(point.Kind == "gauge" || point.Temporality == 2, "Prometheus drops delta values.");
            // Only these two resource attributes become labels of every series.
            var labels = string.Join(",", Identity(point).Concat(Labels(point.Attributes)));
            ulong time = point.Time / Millisecond;
            void Add(string suffix, double value, string more = "") => samples.Add(($"{point.Name}{suffix}{{{labels}{more}}}", time, value));
            if (point.Kind != "histogram")
            {
                Add("", point.Value);
                continue;
            }
            Add("_count", point.Count);
            Add("_sum", point.Sum ?? 0);
            double below = 0;
            for (int i = 0; i < point.Buckets.Length; i++)
                Add("_bucket", below += point.Buckets[i], ",le=" + (i < point.Bounds.Length ? point.Bounds[i] : double.PositiveInfinity)
                    .ToString(CultureInfo.InvariantCulture));
        }
        // The resource is a series of its own. It gets samples from the earliest to the latest time of the request.
        var info = $"target_info{{{string.Join(",", Labels(points[0].Resource))}}}";
        ulong last = points.Max(static point => point.Time / Millisecond);
        for (ulong time = points.Min(static point => point.Time / Millisecond); time < last; time += InfoStep) samples.Add((info, time, 1));
        samples.Add((info, last, 1));

        // Samples are compared with what was stored before the request. The same sample again is not an error.
        foreach (var (key, time, value) in samples)
        {
            if (time + MaxAge < _newest) return $"{key} is too old.";
            if (_series.TryGetValue(key, out var stored) && stored[^1] is var before && (time < before.Time || time == before.Time && value != before.Value))
                return $"{key} has a sample at {time} that is not newer than the last one at {before.Time}.";
        }
        foreach (var (key, time, value) in samples)
        {
            if (!_series.TryGetValue(key, out var stored)) _series.Add(key, stored = []);
            if (stored.Count == 0 || stored[^1].Time < time) stored.Add((time, value));
            _newest = Math.Max(_newest, time);
        }
        return null;
    }

    private static IEnumerable<string> Identity(ReceivedPoint point) =>
        new[] { "service.name", "service.instance.id" }.Select(key => $"{key}={point.Resource[key]}");

    private static IEnumerable<string> Labels(Dictionary<string, object> attributes) => attributes.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
        .Select(static pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}={pair.Value}"));

    internal int Count => _series.Count;

    private IEnumerable<List<(ulong Time, double Value)>> Select(string name, string label) =>
        _series.Where(item => item.Key.StartsWith(name + "{", StringComparison.Ordinal) && item.Key.Contains(label)).Select(static item => item.Value);

    /// <summary>The sum of the increases of all matching series. A lower value than before is a counter that began again.</summary>
    internal double Increase(string name, string label = "") => Select(name, label).Sum(static samples =>
        samples.Zip(samples.Skip(1), static (last, next) => next.Value < last.Value ? next.Value : next.Value - last.Value).Sum());

    /// <summary>What <c>last_over_time</c> returns for each matching series.</summary>
    internal double[] Last(string name) => Select(name, "").Select(static samples => samples[^1].Value).Order().ToArray();
}
