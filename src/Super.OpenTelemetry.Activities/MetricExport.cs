using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// The values of one run at one time, on their way. Its requests are made when they are sent, because only then the
/// result of the export before is known. Prometheus refuses a whole request for one sample that is older than the last
/// one of its series, also of target_info, which spans all times in a request. See docs/metrics-identity.md.
/// </summary>
internal sealed class MetricExport(bool cumulative, IReadOnlyCollection<KeyValuePair<string, string>> resource, IReadOnlyList<MetricData> values)
{
    // Prometheus refuses samples that are much older than its newest ones, by default after about an hour.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private readonly MetricEncoder _encoder = new(cumulative);

    /// <summary>Send everything and return the last problem. Only one export of a run can be on its way.</summary>
    internal async Task<OtlpClient.Reply> SendAsync(Func<byte[], Task<OtlpClient.Reply>> send)
    {
        bool delivered = false;
        OtlpClient.Reply problem = default;
        async Task<bool> Send(IEnumerable<byte[]> requests, bool repeated = false)
        {
            bool all = true;
            foreach (var request in requests)
            {
                var reply = await send(request).ConfigureAwait(false);
                // An answer can get lost after the backend stored the request. Then it refuses the same zeros now, and
                // the values can follow. A backend that wants no zeros at all gets the values without them.
                if (reply.Refused && repeated) continue;
                if (reply is not { Error: null, Rejected: 0 }) problem = reply;
                all &= reply.Error == null;
            }
            return all;
        }

        try
        {
            var fresh = cumulative ? values.Where(static metric => metric.Instrument.Kind != MetricKind.Gauge)
                .SelectMany(static metric => metric.Points).Where(static point => !point.Series.Started).ToArray() : [];
            bool repeated = false;
            foreach (var (series, _, end, _) in fresh)
            {
                if (series.Start < end - MaxAge) series.Start = end - MaxAge;
                repeated |= series.Tried;
                series.Tried = true;
            }

            // One request keeps the order also behind a Collector that sends several at once.
            if (fresh.Length > 0 && !repeated && Encode(static series => !series.Started, totals: true).Take(2).ToArray() is [var single])
                delivered = await Send([single]).ConfigureAwait(false);
            else
            {
                // Zeros alone can be repeated without harm, and each request has a single time.
                foreach (var group in fresh.Select(static point => point.Series).GroupBy(static series => series.Start).OrderBy(static group => group.Key))
                {
                    // Without its zero a value could look like a part of the job before.
                    if (!await Send(Encode(series => !series.Started && series.Start == group.Key, totals: false), repeated).ConfigureAwait(false)) return problem;
                    foreach (var series in group.ToArray()) series.Started = true;
                }
                delivered = await Send(Encode(null, totals: true)).ConfigureAwait(false);
            }
            if (delivered)
                foreach (var point in fresh) point.Series.Started = true;
            return problem;
        }
        finally { Close(delivered); }
    }

    /// <summary>Call this instead of <see cref="SendAsync"/> if the export never leaves.</summary>
    internal void Drop() => Close(delivered: false);

    private void Close(bool delivered)
    {
        foreach (var metric in values)
            foreach (var point in metric.Points) point.Series.Close(delivered ? point.Totals : null);
    }

    // A cumulative series starts with a zero. A backend without start times then sees that it began again, also if its
    // first value is larger than the last one of the job before.
    private IEnumerable<byte[]> Encode(Func<MetricSeries, bool>? zeros, bool totals) => _encoder.Encode(resource, values.Select(metric =>
    {
        bool starts = cumulative && metric.Instrument.Kind != MetricKind.Gauge;
        var points = new List<MetricPoint>();
        if (starts && zeros != null)
            points.AddRange(metric.Points.Where(point => zeros(point.Series))
                .Select(point => new MetricPoint(point.Series, point.Series.Start, point.Series.Start, metric.Instrument.NewTotals())));
        if (totals) points.AddRange(starts ? metric.Points.Select(static point => point with { Start = point.Series.Start }) : metric.Points);
        return metric with { Points = points };
    }).Where(static metric => metric.Points.Count > 0));
}
