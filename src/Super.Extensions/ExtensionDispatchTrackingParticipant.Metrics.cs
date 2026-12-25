using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private IMetricSink[] _metricSinks = [];

    /// <summary>A bound sink takes metrics.</summary>
    internal bool TakesMetrics => _metricSinks.Length > 0;

    private void SubscribeMetrics(ExtensionRegistry registry) =>
        _metricSinks = registry.OfType<IMetricSink>().Where(static sink => sink.AcceptsMetrics).ToArray();

    /// <summary>
    /// Record a valid value for the step with this definition ID. The volume policy and the levels between Off and
    /// Span do not apply, because a metric is an aggregate. False if a rule hides the step or no sink took the value.
    /// </summary>
    internal bool RecordMetric(string id, MetricKind kind, string name, double value, string? unit,
        IReadOnlyList<KeyValuePair<string, object?>> attributes)
    {
        if (!TakesMetrics || !Ready || !EnsureMap().TryGetValue(id, out var step) ||
            SettingsFor(step).Level == ActivityTelemetryLevel.Off || HidesText(step.Activity)) return false;
        // As in RequestSpan, only a whole text shows a credential.
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this, protects: true);
        try
        {
            var redaction = Policy.Redaction;
            // A name with a removed part would mix values that do not belong together.
            if (redaction.RedactEventName(name) != name) return false;
            var changed = new List<string>();
            var measurement = new Measurement(name, kind, value, unit, CustomAttributes.Filter(attributes, redaction, changed), changed);
            bool taken = false;
            foreach (var sink in _metricSinks)
            {
                if (Skip(sink)) continue;
                try
                {
                    sink.OnMetric(this, measurement);
                    Failures.RecordSuccess(sink, nameof(IMetricSink.OnMetric));
                    taken = true;
                }
                catch (Exception ex) { Failures.RecordFailure(sink, nameof(IMetricSink.OnMetric), null, ex, includeMessage: false); }
            }
            return taken;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            Failures.RecordDispatcherFailure("custom metric", ex);
            return false;
        }
    }

    /// <summary>Whether a rule keeps the names and values of this activity out of all telemetry.</summary>
    internal bool HidesText(Activity activity) => Policy.HidesText(activity) || InExcludedContainer(activity);

    /// <summary>Whether a rule keeps this activity out of all automatic telemetry.</summary>
    internal bool IsOff(string id) => !EnsureMap().TryGetValue(id, out var item) || SettingsFor(item).Level == ActivityTelemetryLevel.Off;

    /// <summary>How many credentials the run knows, and the filter for one of its texts.</summary>
    internal (int Secrets, Func<string, string> Scrub) Protection => (SecretCount, Scrub);

    private void FinishMetrics(RunOutcome? outcome)
    {
        var sinks = _metricSinks;
        _metricSinks = [];
        foreach (var sink in sinks)
        {
            if (!Ready || Skip(sink) || SpanRun() is not { } run) continue;
            try
            {
                sink.FinishMetrics(this, run, new(outcome, _unloaded));
                RequestFlush(sink, sink.FlushMetrics);
                Failures.RecordSuccess(sink, nameof(IMetricSink.FinishMetrics));
            }
            catch (Exception ex) { Failures.RecordFailure(sink, nameof(IMetricSink.FinishMetrics), null, ex, includeMessage: false); }
        }
    }
}
