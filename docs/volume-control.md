# Control automatic activity volume

On a short, successful run, the default policy sends the root and up to **ten slowest
other activities**. It skips nested `Sequence` completions. A fault or a run lasting at
least 30 seconds keeps the entire eligible buffer. All destinations share one decision
per activity. [Explicit Track Event calls](app-insights-connection.md) bypass this policy
and can arrive before earlier buffered activities. The [OpenTelemetry exporter](opentelemetry.md#choose-activities)
uses the same decision for its spans, and
[Application Insights](app-insights-transactions.md) for its dependencies. A [Start Span](custom-spans.md)
is sent even if the type, depth, duration or sampling rules leave it out, but it counts towards the limits. [Security events](security-events.md#filters-and-sampling)
honor the levels and the type and depth filters. They skip the sampling, the minimum duration and the limits.

The [run summary](run-summary.md) counts every activity, whatever this policy selects. So do the [metrics](metrics.md), except for
activities at the level `Off`.

[Log messages](logs.md#which-messages-leave) follow the levels, the type and depth filters and the limits, which count them apart
from activities. They skip the sampling and the minimum duration.

## Choose a policy

Open **Project Settings → Super Extensions → Volume policy** and set the JSON in each
execution mode you use. A blank setting or `{}` selects the defaults. Self-hosted callers
use `SuperExtensionsSettingKeys.VolumePolicy` in the settings reader for `UseSuperExtensions`.
The [configuration sources](configuration.md) also accept `SUPER_EXTENSIONS_VOLUME_POLICY`
or an `asset:Name` reference.

For immediate submission of every eligible completion, including nested sequences,
use the following setting. This helps compare checkpoint counts or measure duration
distributions. The default sample favors slow activities and failures, which can skew
averages and percentiles. Hard limits, redaction and queue capacity still apply.

```json
{"successPercent":100,"exclude":[]}
```

For a daily import, this policy keeps slow database calls and the workflow root,
plus a full sample of 5% of otherwise ordinary runs **after filtering**.

```json
{
  "include": ["Company.Import.Database.*", "System.Activities.Statements.Sequence"],
  "maxDepth": 5,
  "minDurationMs": 100,
  "defaultLevel": "Span",
  "slowest": 5,
  "successPercent": 5,
  "slowRunMs": 120000
}
```

The example assumes a `Sequence` root. To keep another root type, include its full
CLR name too. Type patterns are case-sensitive and match the whole name. Use `*` for any
number of characters and `?` for one. A backslash escapes a wildcard, so double it in
a JSON string. A generic activity also matches by its name without type arguments, such as
`` Company.Activities.Lookup`1 ``. An exclusion takes precedence over an inclusion.

## Defaults and limits

| Field | Default | Meaning and valid values |
| --- | --- | --- |
| `include` | `[]` | Allow all types. A nonempty array requires a match. |
| `exclude` | Nested `System.Activities.Statements.Sequence` | Supplying an array replaces this default. An empty array restores all containers. An explicit exclusion also applies to the root. |
| `maxDepth` | Unlimited | 0–1,024. The tracked definition is depth zero. Each child adds one, independent of hierarchy subscriptions. |
| `minDurationMs` | 0 | 0–86,400,000. A positive threshold excludes missing durations. The root bypasses depth and duration tests. |
| `defaultLevel` | `Inherit` | Fallback when no [activity rule](activity-rules.md) or other [source of the capture level](capture-level.md) specifies one. |
| `successPercent` | 0 | 0–100. Percentage of successful runs that keep all eligible activities. At 100, skip buffering. |
| `slowest` | 10 | 0–4,096 non-root activities with measured durations. Ties favor earlier records. |
| `slowRunMs` | 30,000 | 0–86,400,000. Keep all eligible activities at or above this elapsed time. Zero disables this condition. |
| `bufferEvents` | 4,096 | 1–65,536 terminal activity records. Multiple destinations share a slot. |
| `bufferBytes` | 8,388,608 | 1–67,108,864 estimated bytes. Each destination is charged separately. In a trace, a failed activity counts with the longest message that the [redaction policy](redaction-policy.md) allows. |
| `fallbackPercent` | 0 | 0–100. Percentage retained in full after exceeding either buffer limit. |
| `perJob` | 10,000 | 1–1,000,000 selected activities per dispatcher. |
| `perMinute` | 5,000 | 1–1,000,000 per fixed 60-second window, starting at the first eligible submission. |
| `flushIntervalMs` | 60,000 | 1–86,400,000. The next eligible submission after this interval releases the earlier batch. |

Numbers must be integers. Each list accepts up to 64 patterns of 1–512 characters.
The policy accepts up to 16,384 characters. Duplicate or unknown keys and invalid
values suppress automatic activity telemetry and argument delivery with a warning.
A failed asset lookup follows the [configuration failure policy](configuration.md).

## What the dispatcher keeps

1. The first matching activity rule can select a level by type, display name or retained
   designer ID. `Off` suppresses telemetry. `Summary` reserves counts for a summary
   consumer. Neither sends individual activity events. `Errors` allows faulted records.
   `Span` allows completions without arguments. `Span+Arguments` also permits eligible
   arguments when capture is enabled. `Inherit` uses the run default, which otherwise
   permits completions and eligible arguments. The [capture and privacy rules](telemetry-capture.md)
   always apply. This package sends no standalone job summary.
2. The dispatcher groups synchronous [sink submissions](sink-delivery.md) from
   `OnActivityClosed` for one terminal record. Faulted activities bypass the type, depth
   and duration filters. Levels still apply. The framework runs observers even when
   it suppresses an event. Only detached, redacted snapshots enter the buffer.
3. At completion, a fault anywhere in the observed run, including a handled business
   exception, promotes the eligible stream. Canceled, aborted and terminated runs also
   keep the remaining buffer. In a trace, the activities that a run leaves open follow the
   buffer within the same limits. Super measures elapsed time from the first observed
   tracking record to the terminal workflow record. For other successes, one random
   draw per dispatcher determines whether to keep the full buffer or the root and
   slowest activities. Selected records preserve delivery order and original timestamps.
4. A persist or unload record releases pending activities before the store operation.
   An interval flush also releases its whole prefix. No background timer wakes an idle
   job. A later decision cannot retract sent events. Reload starts a fresh dispatcher
   and budget. A changed or failed configuration discards pending snapshots before
   rebinding and preserves the limits already spent on that dispatcher.

### Memory and delivery

The byte estimate charges UTF-16 string contents plus 512 bytes per snapshot and
128 per property. It counts repeated strings at every destination. This bounds what
the selection buffer retains. It excludes producer work, runtime overhead and downstream
queues. If the next item would exceed either budget, Super uses the run's random draw
against `fallbackPercent` for both the pending prefix and later arrivals. At 0%, only
roots and faulted activities survive until a fault promotes future records. Already
discarded records cannot be recovered.

Per-job and per-minute limits apply to **all** selections, including immediate mode,
partial batches and fallback. Super reserves available slots for known roots and
faults before ordinary records in a batch. It cannot reserve a slot for a future
unknown fault once a previous batch has consumed the budget. The windows are local
to a dispatcher. Concurrent runs and explicit business events can exceed a
destination's aggregate limit.

Read `context.Run.Volume` in `OnRunCompleted` for `Selected`, `Filtered`, `SampledOut`,
`Limited`, `OverflowDropped`, `Discarded`, `PartialFlushes` and `Fallback`. Only records
submitted for selection count. A producer can suppress an event before submission.
In [Get Super Status](diagnostics.md), compare `Volume` with `Sinks` to distinguish
selection from delivery. A sampled-out activity never counts as a sink drop.
The job span of a trace, and an open activity that an earlier span already names as its
parent, are sent outside sampling and limits. So is a Start Span that a [log message](logs.md#which-span-a-message-names) names.
Check each pipeline's `DroppedCount` and `FailedCount` separately. A full, closed or
failing queue can still lose selected events. The default queue holds one 4,096-event
tail when empty. Size custom queues for larger bursts. Process exit drains admitted
queue entries only. Pending selections remain in memory until a decision or partial flush.

## Reference measurement

The [loop test](../tests/Super.AppInsights.Activities.Tests/VolumePolicyTests.cs) runs
1,000 iterations of `ForEach<int>`, each with one `Sequence` and one no-op code activity.
Capture is off. A second observer counts every completion. A local consumer also ran
the packed Application Insights adapter twice per runtime with an in-memory destination.

| Runtime | Completions | Previous events | Default events |
| --- | ---: | ---: | ---: |
| .NET 6.0.36 | 2,001 | 2,001 | 11 |
| .NET 8.0.34 | 2,001 | 2,001 | 11 |
| .NET 10.0.10 | 2,001 | 2,001 | 11 |

All six runs sent the loop root and ten leaf completions. The previous behavior
sent about **182 times** as many events. The new defaults cut the count by **99.45%**.
Actual savings depend on activity mix, duration, failures and payload size.
This measures in-process delivery. It does not measure Robot overhead or Azure billing.

[OpenTelemetry's sampling guidance](https://opentelemetry.io/docs/concepts/sampling/)
explains the trade-off between deciding up front and waiting for the outcome.
Super makes the decision in one workflow dispatcher. Check [Azure Monitor service
limits](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/service-limits)
across all senders. [UiPath's Verbose log limit](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels)
governs the Robot's own logging independently.
