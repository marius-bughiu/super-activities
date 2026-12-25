![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Extensions.Abstractions

Implement a batch destination or observe workflow activity without taking a UiPath,
designer or CoreWF dependency. This library targets .NET 6 and later. Its public
types use the `Super.Extensions` namespace. A host running the workflow supplies
`M.Super.Extensions` and manages the queue.

## Write a sink

```csharp
using Super.Extensions;

public sealed class CountingSink : ISink
{
    public long Count { get; private set; }

    public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Count += batch.Count;
        return ValueTask.CompletedTask;
    }
}
```

A single worker calls the sink with ordered batches of immutable string snapshots.
Honor cancellation and handle duplicates when retries are enabled. Format and
redact all dimensions before submission. See the [queue and shutdown guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/sink-delivery.md)
and [complete sample](https://github.com/marius-bughiu/super-activities/tree/main/tests/Super.ContractSample).

## Read settings

Implement [configuration and asset providers](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md)
for a host or accept an `IConfigurationResolver` from the runtime. These interfaces
use the same experimental diagnostic as observers.

## Detect sensitive text

Use the experimental `RedactionDetectors.Default.Find(text)` to locate common patterns offline.
Pass names from `RedactionDetectors.Names` to the constructor to use only those detectors, and a
time limit to search long documents. The limit of the constructor counts for each regular expression
operation. Pass another one to `Find` to limit the whole search.
Each result describes a range in the original text. Use `IRedactionPolicy.Redact` for the
run's configured replacement or omission. Review the
[detectors and limits](https://github.com/marius-bughiu/super-activities/blob/main/docs/redaction-policy.md)
before enabling capture. Keep credentials and personal information out of free text.

## Observe a workflow

Opt into `SUPEREXP001` only around code that uses the experimental observer,
lifecycle, enrichment or redaction APIs. Follow the [registration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/extension-contracts.md)
and check [version compatibility](https://github.com/marius-bughiu/super-activities/blob/main/docs/versioning.md)
before upgrading. This package contributes no activities or designer pages.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.Abstractions.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
