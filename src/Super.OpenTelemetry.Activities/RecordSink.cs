using System.Diagnostics;
using System.Runtime.CompilerServices;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>Exports queued spans or log messages on the pipeline's worker. Each problem is reported once.</summary>
/// <param name="kind">What the records are called in a report.</param>
/// <param name="run">The run of a record now, and as its first record described it. Both choose the resource.</param>
/// <param name="write">Writes the fields of one record.</param>
/// <param name="settings">For the signal of these records.</param>
/// <param name="client">For its address.</param>
/// <param name="log">Receives the reports.</param>
internal sealed class RecordSink<T>(string kind, Func<T, (RunContext Run, RunContext Origin)> run, Action<ProtoWriter, T> write,
    OtlpSettings settings, OtlpClient client, Action<string, TraceEventType> log) : ISink, IDisposable where T : class
{
    // Queue items carry text only. The record stays reachable for as long as its item is in the queue.
    private readonly ConditionalWeakTable<SinkEvent, T> _records = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    internal SinkEvent Wrap(T record)
    {
        var item = new SinkEvent("record");
        _records.Add(item, record);
        return item;
    }

    public async ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        // After a flush gave up, the pipeline still hands over the remaining batches to count them.
        cancellationToken.ThrowIfCancellationRequested();
        var records = batch.Select(item => _records.TryGetValue(item, out var record) ? record : null).OfType<T>();
        bool failed = false;
        // A host can share one instance between runs. Each run has its own resource.
        foreach (var group in records.GroupBy(run))
        {
            foreach (var request in OtlpRequest.Encode(settings.Resource.For(group.Key.Run, group.Key.Origin), group, write))
            {
                var reply = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (reply.Error != null)
                {
                    failed = true;
                    // The flush already reported the loss when it stopped waiting.
                    cancellationToken.ThrowIfCancellationRequested();
                    Report($"The OpenTelemetry collector {reply.Error}. Some {kind} were not delivered.");
                }
                else if (reply.Rejected > 0)
                {
                    failed = true;
                    Report($"The OpenTelemetry collector accepted a request but rejected some of its {kind}.");
                }
            }
        }
        // The pipeline counts whole batches. A batch that lost a request or a record counts as failed.
        if (failed) throw new InvalidOperationException("The batch was not fully delivered.");
    }

    internal void Report(string message)
    {
        lock (_reported)
            if (!_reported.Add(message)) return;
        log(message, TraceEventType.Warning);
    }

    internal void ReportTimeout() =>
        Report($"OpenTelemetry flush timed out after {settings.FlushTimeout.TotalSeconds:0} s. Unsent {kind} may be lost.");

    public void Dispose() => client.Dispose();
}
