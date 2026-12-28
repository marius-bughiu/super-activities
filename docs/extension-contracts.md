# Build an observer or batch sink

Reference **M.Super.Extensions.Abstractions** in a plain `net6.0` class library.
The contracts use `Super.Extensions` and have no NuGet runtime dependencies.
[The sample](../tests/Super.ContractSample/CompletionObserver.cs) builds with that
reference alone. [Run it offline](../samples/completion-observer) with a synthetic
completion and an in-memory callback. The [host test](../tests/Super.Extensions.Tests/ContractTests.cs)
runs the sample inside a workflow and checks delivery through the runtime queue.
For trace correlation, use the [schema field](telemetry/1.2.0.md)
`io.github.marius_bughiu.super.trace.id` with the run's 32-digit hexadecimal trace ID.
An arbitrary dimension such as `TraceId` goes through content detection and can be
masked if its random digits match a card number pattern.

| What the plugin needs | Package |
| --- | --- |
| Ordered batches of formatted string events | Abstractions, using `ISink` and `SinkEvent` |
| Activity observations, run lifecycle, enrichment or redaction | Abstractions, with `SUPEREXP001` opt-in |
| [Orchestrator API requests](orchestrator.md) without a workflow host | Core, which restores Abstractions |
| Checking a child before it is scheduled, or wrapping its execution | Extensions, using [Super Scope](super-scope.md) and `ISuperScopeInterceptor` |
| Access to definitions, filtered argument snapshots, bookmarks, fault details or the queue implementation | Extensions, with the corresponding host APIs |

## Observe completions

This example uses the diagnostic only in the file that depends on the experimental
interfaces. Check the [compatibility policy](versioning.md#observer-and-sink-compatibility)
before upgrading.

```csharp
using Super.Extensions;

[assembly: SuperExtension(typeof(CountSteps))]

#pragma warning disable SUPEREXP001
public sealed class CountSteps : IActivityObserver
{
    public string Name => "Count steps";
    public ObserverCapabilities Capabilities =>
        ObserverCapabilities.Activities | ObserverCapabilities.Lifecycle;
    public int Count { get; private set; }

    public void OnActivityClosed(ActivityObservation activity)
    {
        if (!activity.IsRoot && activity.State == ActivityState.Closed) Count++;
    }

    public void OnRun(RunObservation observation)
    {
        if (observation.Stage == RunStage.Completed)
            Console.WriteLine($"Completed steps {Count}");
    }
}
#pragma warning restore SUPEREXP001
```

For project discovery, ship a public concrete class with a public parameterless
constructor in the declaring assembly. Install the plugin as a direct project
dependency with a matching assembly name. For `M.Super.*` package IDs omit the
`M.` prefix on the assembly. Install the runtime and place **Super Initialize**
first. Select **Run lifecycle** under **Additional events** for this example.
Select **Activity hierarchy** too if requesting parent and depth data. The runtime has
to choose its [tracking profile](workflow-events.md) before discovering plugins.

Use a unique name. The first valid registration for a name wins. Activation reads
the capabilities and order once. Lower order runs first, ties follow registration
order, and existing `IActivityExtension` plugins have order zero. An observer
implementing both interfaces takes the existing extension path once. The inventory
and optional type allow-list use the implementation's full name.

In a custom host, supply `SuperExtensions.Adapt(observer)` to `UseSuperExtensions`
before invocation. The host owns the supplied observer. Create one per run or
synchronize any shared state. The runtime disposes discovered plugins. An unload
and reload can create a fresh observer, so this counter covers one activation.

## Decide which data to send

- The default capability is **Activities**. Request **Lifecycle** independently.
  **Hierarchy** and **Arguments** modify activity observations only. Filtered
  records can leave gaps in sequence numbers. Elapsed time needs a matching start.
- [Activity rules](activity-rules.md) apply before observer delivery. Off and
  Summary skip individual records. Errors can yield a fault without a start.
  Activity callbacks can arrive after the body has run.
- In a custom host, enable `captureArguments` explicitly when needed. The observer
  must also request **Arguments**. The runtime supplies a read-only dictionary of
  filtered strings formatted with the run's redaction settings. Buffered records
  have no values. Review identifiers, names, labels and formatted values before
  export. Any of them can still contain sensitive information.
- The observer decides which events to create and explicitly calls any
  `IEventEnricher` first and `IEventRedactor` last. Discard a null result or a
  processing failure. `SinkPipeline.TryEnqueue` submissions during completion callbacks
  share the dispatcher's [volume policy](volume-control.md) before entering each
  [bounded queue](sink-delivery.md). An observer that counts callbacks can therefore
  see more completions than its sink. Implementing a sink or filter alone does not
  register a workflow observer.

## Upgrade existing plugins

Both observer APIs now receive string snapshots. The legacy `Arguments` dictionary
retains its object signature. Remove any casts to live input types before upgrading.
Use the [shared detector library](redaction-policy.md) for additional properties.

Restore the transitive dependencies or deploy `Super.Extensions.Abstractions.dll` and
`Super.Extensions.Core.dll` alongside `Super.Extensions.dll`. The runtime uses
[type forwarding](https://learn.microsoft.com/en-us/dotnet/standard/assembly/type-forwarding)
for `ISink`, `SinkEvent`, `SuperExtensionAttribute`, `ActivityState` and `RunOutcome`.
Existing activity callbacks and custom host registration remain available. Plugins
that need the original runtime types can keep their Extensions reference. For
migration from the published 1.0.1 global registry, follow the
[runtime notes](../src/Super.Extensions/CHANGELOG.md).
