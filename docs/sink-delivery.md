# Deliver events from an extension

Use one [SinkPipeline](../src/Super.Extensions/SinkPipeline.cs) per destination and run.
Create it in your extension, enqueue in callbacks and dispose it when the run ends.
Super disposes discovered extensions that implement `IDisposable`. A self-hosted caller
owns the extensions it supplies and should dispose them after invocation.

## Send an event

This self-hosted example needs the M.Super.Extensions package. It submits one event, waits
for its batch and prints the number of successfully exported events. Replace `CountSink`
with your destination. Use a transport that observes the cancellation token.

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Super.Extensions;

using var sender = new SinkPipeline(new CountSink(), new SinkOptions
{
    DrainTimeout = TimeSpan.FromSeconds(2),
});
var fields = new Dictionary<string, string> { ["state"] = "Closed" };
if (!sender.TryEnqueue(new SinkEvent("Step", fields, DateTime.UtcNow)))
    Console.WriteLine("Event dropped");
if (!sender.Flush()) Console.WriteLine("Drain timed out");
Console.WriteLine(sender.ExportedCount);

sealed class CountSink : ISink
{
    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Console.WriteLine(batch.Count);
        return ValueTask.CompletedTask;
    }
}
```

In an activity callback, first check `context.Settings.ShouldEmit(context.State)`. Use
`context.EventTime` for the event time. Format mutable objects and apply the run's
[redaction rules](telemetry-capture.md) on the workflow thread before calling
`TryEnqueue`. [SinkEvent](../src/Super.Extensions/ISink.cs) copies the string dictionary
and accepts an optional UTC timestamp. It cannot determine whether a string contains a
secret. Keep event names fixed, omit sensitive values and never capture a workflow
context in the sink. The worker starts without the producer's execution context.

## Queue and worker behavior

| Setting | Default | Effect |
| --- | ---: | --- |
| `Capacity` | 512 | Pending events in addition to the batch being exported |
| `BatchSize` | 64 | Maximum events handed to the sink at once |
| `BatchDelay` | 100 ms | Time the worker allows a partial batch to fill when ready to read |
| `MaxRetries` | 2 | Extra attempts on export exceptions |
| `RetryDelay` | 100 ms | First backoff, doubled for each retry up to 30 seconds |
| `DrainTimeout` | 2 s | Maximum caller wait per drain, adjustable from 1 ms to 60 s |
| `ReportShutdownTimeout` | true | Warn the activating job on load-context or process shutdown timeout |

The bounded [channel](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels#full-mode-behavior)
uses `TryWrite` in Wait mode. A full or closing queue rejects the new event immediately and
increments `DroppedCount`. One worker delivers admitted events in order. When a batch
throws, its retry precedes later batches. Retrying a partially accepted batch can duplicate
events. Use an idempotent destination or set `MaxRetries = 0` for transports that own replay.
The [Application Insights adapter](../src/Super.AppInsights.Activities/TelemetryDelivery.cs)
uses the latter policy so the SDK controls retry and optional offline storage.

`AcceptedCount` includes queued and in-flight work. `RetryCount` counts extra batch
attempts. A successful return from the sink increments `ExportedCount` by the batch size.
If the sink ultimately throws, the whole batch contributes to `FailedCount` and later
batches can proceed. These counts describe the sink's response, not downstream ingestion.

## Waiting and shutdown

- For normal callbacks use `TryEnqueue`. At the root, `Flush()` skips the batch delay and
  waits through the events admitted so far. It returns false on timeout. A completed
  drain can include failed events, so check the counters too.
- `EnqueueAndFlush` lets an explicit caller wait through its own batch. The result is
  `Rejected`, `TimedOut` or `Drained`. The latter two mean the event entered the queue.
  A later batch cannot extend the caller's wait. A timeout leaves the work eligible to finish.
- `Dispose` stops admission and requests a drain. If a flush already timed out and no
  new events arrived, disposal does not charge a second deadline. Once the wait expires,
  cancellation runs off the caller thread. An uncooperative sink can continue to occupy its
  worker. The worker calls the sink's `IDisposable.Dispose` only after export finishes.
- Unloading a plugin stops its pipelines. At normal process exit, pipelines sharing a
  loaded copy of Extensions start draining together against one clock, with the shortest
  deadlines checked first. Separate runtime copies have independent shutdown handlers.
  A forced process kill can lose pending data. The queue lives in memory.

For attended jobs, start with a short deadline. For unattended jobs, allow more time within
the host's termination window. The [App Insights settings](app-insights-connection.md#delivery-settings-by-robot)
retain their own existing defaults. Test with a slow endpoint before rollout.

The [pipeline tests](../tests/Super.Extensions.Tests/SinkPipelineTests.cs) cover overload,
worker failure, order, cancellation and unload. The [benchmarks](../bench/README.md)
measure the cost of admitting and rejecting events on the producer thread.
