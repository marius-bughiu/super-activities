using System.Diagnostics;
using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Exports queued spans on the pipeline's worker. Each problem is reported once.</summary>
internal sealed class SpanSink(OtlpSettings settings, OtlpClient client, Action<string, TraceEventType> log) : ISink, IDisposable
{
    // Queue items carry text only. The span stays reachable for as long as its item is in the queue.
    private readonly ConditionalWeakTable<SinkEvent, SpanRecord> _spans = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    internal SinkEvent Wrap(SpanRecord span)
    {
        var item = new SinkEvent("span");
        _spans.Add(item, span);
        return item;
    }

    public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        // After a flush gave up, the pipeline still hands over the remaining batches to count them.
        cancellationToken.ThrowIfCancellationRequested();
        var encoder = new SpanEncoder(settings);
        var spans = batch.Select(item => _spans.TryGetValue(item, out var span) ? span : null).OfType<SpanRecord>();
        bool failed = false;
        // A host can share one instance between runs. Each run has its own resource.
        foreach (var run in spans.GroupBy(static span => (span.Run, span.Origin)))
        {
            foreach (var request in OtlpRequest.Encode(settings.Resource.For(run.Key.Run, run.Key.Origin), run, encoder.Write))
            {
                var reply = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (reply.Error != null)
                {
                    failed = true;
                    // The flush already reported the loss when it stopped waiting.
                    cancellationToken.ThrowIfCancellationRequested();
                    Report($"The OpenTelemetry collector {reply.Error}. Some spans were not delivered.");
                }
                else if (reply.Rejected > 0)
                {
                    failed = true;
                    Report("The OpenTelemetry collector accepted a request but rejected some of its spans.");
                }
            }
        }
        // The pipeline counts whole batches. A batch that lost a request or a span counts as failed.
        if (failed) throw new InvalidOperationException("The batch was not fully delivered.");
    }

    internal void Report(string message)
    {
        lock (_reported)
            if (!_reported.Add(message)) return;
        log(message, TraceEventType.Warning);
    }

    public void Dispose() => client.Dispose();
}
