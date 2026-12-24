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
`TryEnqueue`. [SinkEvent](../src/Super.Extensions.Abstractions/ISink.cs) copies the string dictionary
and accepts an optional UTC timestamp. It cannot determine whether a string contains a
secret. Keep event names fixed, omit sensitive values and never capture a workflow
context in the sink. The worker starts without the producer's execution context.

The pipeline applies the [redaction policy](redaction-policy.md) synchronously before admission.
An omitted name rejects the event and increments `DroppedCount`. A changed name or property
produces a new snapshot. The optional callback on `EnqueueAndFlush` identifies that snapshot
before the admission attempt, even if the queue then rejects it. Only synchronous callback
scope carries the run policy. Format additional properties with `SerializeProperties` at
their source, where their types, label pairs and property allow-list are known.

## Automatic activity selection

Call `TryEnqueue` synchronously in `OnActivityClosed`. The dispatcher applies one
[volume decision](volume-control.md) to all sinks for that activity. A `true` return
can include a buffered or filtered event. `context.Run.Volume` counts selected activities
once across sinks, while `AcceptedCount` counts actual admissions to this pipeline.
Outside terminal activity callbacks, `TryEnqueue` attempts immediate queue admission.
Use `TryEnqueueExplicit` for a named business event that should bypass activity sampling.
In an activity, pass the sending `ActivityContext` to `TryEnqueueExplicit` or the three-argument
`EnqueueAndFlush` overload so nested workflows use their own redaction rules and counters.

By default, the dispatcher buffers up to 4,096 activities or an estimated 8 MiB.
A persist or unload record releases pending events, as does the next eligible
submission after 60 seconds. Partial and final selections share limits of 10,000
activities per dispatcher and 5,000 per fixed one-minute window. A selected event
can still encounter a full destination queue.

A persist record also waits for the queues of all sinks together, at most two seconds or half of the
host's time for the save. An unload lets the sinks send while the host saves and then
[drains them](workflow-attachment.md#delivery-before-a-save) when it releases the extensions. A
checkpoint that runs out of time leaves the events in the queue. Your sink needs no code for this. It
applies to every `SinkPipeline` that has received an event of the run.

## Queue and worker behavior

| Setting | Default | Effect |
| --- | ---: | --- |
| `DiagnosticName` | Sink type name | Groups per-run delivery counts under a public label |
| `Capacity` | 4,096 | Pending events in addition to the batch being exported |
| `BatchSize` | 64 | Maximum events handed to the sink at once, capped at the queue capacity |
| `BatchDelay` | 100 ms | Time the worker allows a partial batch to fill when ready to read |
| `MaxRetries` | 2 | Extra attempts on export exceptions |
| `RetryDelay` | 100 ms | First backoff, doubled for each retry up to 30 seconds |
| `DrainTimeout` | 2 s | Maximum caller wait per drain, adjustable from 1 ms to 60 s |
| `ReportShutdownTimeout` | true | Warn the activating job on a new disposal, unload or exit timeout |

An empty default queue can accept one event per activity from a full default selection
buffer. The [standalone Track Event sender](app-insights-connection.md#track-event)
uses a smaller queue of 512 pending events.

The bounded [channel](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels#full-mode-behavior)
uses `TryWrite` in Wait mode. A full or closing queue rejects the new event immediately and
increments `DroppedCount`. One worker delivers admitted events in order. When a batch
throws, its retry precedes later batches. Retrying a partially accepted batch can duplicate
events. Use an idempotent destination or set `MaxRetries = 0` for transports that own replay.
The [Application Insights adapter](../src/Super.AppInsights.Activities/TelemetryDelivery.cs)
uses the latter policy so the SDK controls retry and optional offline storage. The
[OpenTelemetry exporter](opentelemetry.md#delivery-and-the-end-of-a-job) does too, because OTLP
defines which failures to repeat.

`AcceptedCount` includes queued and in-flight work. `RetryCount` counts extra batch
attempts. A successful return from the sink increments `ExportedCount` by the batch size.
If the sink ultimately throws, the whole batch contributes to `FailedCount` and later
batches can proceed. These counts describe the sink's response. Check downstream ingestion separately.

## Identify a sink in diagnostics

For HTTP destinations, resolve [OutboundHttp](outbound-http.md) when creating
the sender. Use its client factory and call `RegisterSink` for every workflow
binding with the same public name as the pipeline. This lets Check Super
Connections test the actual address separately from delivery.

Set `SinkOptions.DiagnosticName` to a stable public label such as `Orders.Audit`.
Start with an ASCII letter and use up to 64 ASCII letters, digits, dots, underscores
or hyphens. The default uses the simple type name without generic arity, falling back
to `Sink` if invalid. Keep customer names, destinations and credentials out of labels.

Pipelines created during discovery register their labels at startup. For a sink created
by the host before initialization, implement `ISinkExtension` on its extension. Return
the same label from `SinkName`, or null while inactive.

[Get Super Status](diagnostics.md) groups `Sinks` by label within each run. Two pipelines
with the same label contribute to one count. Two workflows sharing a pipeline keep
separate counts, even in a mixed batch. `Pending` covers queued and in-flight work.
Events awaiting activity selection have yet to enter these counts. A call outside a
workflow scope without an explicit context contributes only to the pipeline totals.

## Waiting and shutdown

- In `OnActivityClosed`, call `context.FlushOnCompletion(() => sender.Flush())` when
  `context.IsRoot`, even when the root event is hidden. This defers the drain until after
  selection. Only the last request per extension runs, so combine drains in one action.
- `Flush()` skips the batch delay and waits through the events already admitted to the queue.
  Calling it directly inside the callback can miss buffered events. It returns false on
  timeout. A completed drain can include failed events, so check the counters too.
- `EnqueueAndFlush` lets an explicit caller wait through its own batch. The result is
  `Rejected`, `TimedOut` or `Drained`. The latter two mean the event entered the queue.
  A later batch cannot extend the caller's wait. A timeout leaves the work eligible to finish.
- `Dispose` stops admission and requests a drain. A preceding flush of the same events
  shares its deadline with disposal. Once the wait expires,
  cancellation runs off the caller thread. The caller does not wait for the sink to end. It only waits
  for the warning in the Robot log, up to one second if the log hangs. The warning says whether events may be lost or
  only the cleanup of the sink is late. An uncooperative sink can continue to occupy its
  worker. The worker calls the sink's `IDisposable.Dispose` only after export finishes.
  `Completion` lets a host observe final cleanup after a timeout. It can remain incomplete
  while the sink is stuck. Keep any additional wait out of workflow callbacks.
- Unloading a plugin stops its pipelines. At normal process exit, pipelines sharing a
  loaded copy of Extensions start draining together against one clock, with the shortest
  deadlines checked first. All of them are cancelled before any warning is written.
  Separate runtime copies have independent shutdown handlers.
  A forced process kill can lose pending data. The queue lives in memory.
  Shutdown drains only admitted queue entries. Even a normal exit before workflow
  completion can lose unselected activity snapshots in the dispatcher's memory.

On .NET 6, 8 and 10 a plugin can receive its unload callback before the default context
at process exit. The [runtime raises the same event](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Runtime/Loader/AssemblyLoadContext.cs#L426-L445)
as a host unloading a single plugin. Super checks for that runtime's `OnProcessExit`
stack frame during plugin unload. No stack is logged. If the frame is unavailable,
the plugin drains independently and several early plugin waits can add up.
Recheck [both initialization orders](../tests/Super.Extensions.Tests/SinkProcessTests.cs)
on runtime upgrades.

For attended jobs, start with a short deadline. For unattended jobs, allow more time within
the host's termination window. At the end of a job `DrainTimeout` limits all waits for one sink together. The waits
for several sinks add up. Only the [security destinations](security-events.md) share one limit.
The [App Insights settings](app-insights-connection.md#delivery-settings-by-robot)
retain their own existing defaults. Test with a slow endpoint before rollout.

The [pipeline tests](../tests/Super.Extensions.Tests/SinkPipelineTests.cs) cover overload,
worker failure, order, cancellation and unload. The [benchmarks](../bench/README.md)
measure the cost of admitting and rejecting events on the producer thread.
