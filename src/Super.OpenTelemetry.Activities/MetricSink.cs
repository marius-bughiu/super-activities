using System.Diagnostics;
using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Sends metrics on the pipeline's worker. Each problem is reported once.</summary>
internal sealed class MetricSink(OtlpClient client, Action<string, TraceEventType> log) : ISink, IDisposable
{
    // Queue items carry text only. See RecordSink.
    private readonly ConditionalWeakTable<SinkEvent, MetricExport> _exports = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    internal SinkEvent Wrap(MetricExport export)
    {
        var item = new SinkEvent("metrics");
        _exports.Add(item, export);
        return item;
    }

    public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        bool failed = false;
        foreach (var item in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_exports.TryGetValue(item, out var export)) continue;
            var reply = await export.SendAsync(request => client.SendAsync(request, cancellationToken)).ConfigureAwait(false);
            if (reply is { Error: null, Rejected: 0 }) continue;
            failed = true;
            cancellationToken.ThrowIfCancellationRequested();
            Report(reply.Error != null ? $"The metrics address {reply.Error}. Some metrics were not delivered."
                : "The metrics address accepted a request but rejected some of its values.");
        }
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
