# Decision on the identity of metrics

**2026-12-26 · Implemented in source and checked with a real Prometheus · Check on a Robot pending**

Send cumulative values that start with a zero for every run, and reuse a small set of `service.instance.id` values. Each run
holds one of them alone. Send delta values where the [preset](metrics.md#temporality) needs them, with the same identity.

## The problem

A job is a short process, and a computer can run several at once. OpenTelemetry allows
[one writer for each stream](https://opentelemetry.io/docs/specs/otel/metrics/data-model/#single-writer), and
`service.instance.id` has to [tell instances apart that exist at the same time](https://opentelemetry.io/docs/specs/semconv/resource/service/).

- With the job key as the ID, each job adds a full set of series to Prometheus. Most of them get two values.
- Without an ID, two jobs at the same time write to one series. Their totals look like a counter that starts again and again,
  and the sums are wrong.

## The design

1. **A slot is the identity.** A run opens the first free file of up to 64 in
   `SuperActivities/MetricSlots` in the local application data of its user, and locks it until its last request has left. The operating system
   removes the lock when a process ends in any way. The file holds a random ID and the time of the last value. The ID and the
   name of the computer form `service.instance.id`. So the number of series follows the largest number of
   jobs that ran at the same time. Every user of a computer has an own folder. If you configure an ID, Super adds a checksum of
   the path of the folder and the number of the slot. A random part would be new in every new container.
   A run that stops waiting for its last request keeps its slot until the exporter has given up on that request.
2. **A run starts each series with zero.** The first request has two points for a series: a zero one millisecond after the
   export before, or after the start of the run, and the total. OpenTelemetry describes this under
   [unknown start time](https://opentelemetry.io/docs/specs/otel/metrics/data-model/#cumulative-streams-handling-unknown-start-time). Prometheus sees a
   counter that began again, even if the new total is larger than the last one of the run before.
3. **Times never repeat.** Prometheus keeps milliseconds and refuses a request with a value that is not newer. A run starts one millisecond after the
   last value in the slot, also if the clock went back by less than ten minutes. So the times of very short runs can be
   some milliseconds ahead of the clock, and a query at the same moment does not see their last values yet. A series that begins late in a long
   run has a zero of ten minutes ago at most, because Prometheus refuses values that are about an hour old.
4. **A failed request is repeated without harm.** Prometheus stores all samples of a request or none, and refuses it for one that is
   too old. An answer can also get lost after the request was stored. So the next export of the run sends the zeros of the
   failed one alone, with their old time. If they are accepted or already there, the totals follow. Without a zero no total
   leaves.
5. **A large export sends its zeros first.** Prometheus writes `target_info` for all times from the earliest to the latest one in a
   request. If a second request began with the zeros again, it would be refused. So above 900 KB each request has one time only. A
   smaller export stays one request, because a Collector can change the order of several.

If no slot is free or the folder cannot be written, the run uses a random ID and says so with `SUPER-D021`. More series are
better than wrong numbers.

## Alternatives

| Alternative | Why not |
| --- | --- |
| Delta values with [`otlp-deltatocumulative`](https://prometheus.io/docs/prometheus/latest/feature_flags/) in Prometheus | Needs a feature flag that Prometheus describes as deprecated. Its totals are in memory and are lost at a restart. |
| Delta values with [`otlp-native-delta-ingestion`](https://prometheus.io/docs/prometheus/latest/feature_flags/) | Needs a feature flag, too. Queries need `sum_over_time` in place of `increase`. Without a flag, Prometheus answers with success and drops the values. |
| [`delta_to_cumulative`](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/v0.167.0/processor/deltatocumulativeprocessor) in the Collector | Needs one Collector with the memory of all series. It forgets a series after five minutes by default. The next value is then a new total and not an increase, so the sums are too low for jobs that run less often. It also refuses values that are not in order, so concurrent jobs need different identities there too. The guide [advises against it](metrics.md#prometheus). |
| Totals that are saved between jobs | Every job would have to read and write the totals of all others. A crash or a second user would damage them. |
| A named mutex | [The thread that took it](https://learn.microsoft.com/en-us/dotnet/api/system.threading.mutex) has to release it, and a workflow changes threads. |

## Evidence

- [MetricTests](../tests/Super.OpenTelemetry.Activities.Tests/MetricTests.cs) runs 21 jobs, eight in a row, five at once and
  eight in a row, jobs of two users with one configured ID, and jobs whose requests fail before or after they were stored. A
  [model](../tests/Super.OpenTelemetry.Activities.Tests/PrometheusModel.cs) of the rules above refuses or stores whole requests,
  adds up the values and counts the series. The first version of this design failed it, because two short jobs
  shared one millisecond.
- [MetricStoreTests](../tests/Super.OpenTelemetry.Activities.Tests/MetricStoreTests.cs) checks the locks, damaged files, clocks that go back and full folders. It also compares the sums of
  200 random sequences of runs, series and failures.
- The [Prometheus check](../tools/integration/README.md#prometheus) repeats the 21 jobs, a large export and a lost answer with Prometheus 3.17.0.
  It passed on 2026-12-26.

Behavior of other programs is from Prometheus 3.17.0 and version 0.167.0 of the Collector's contrib distribution. Sources are the
pages above, the [Prometheus guide](https://prometheus.io/docs/guides/opentelemetry/) and
its code for [OTLP](https://github.com/prometheus/prometheus/tree/v3.17.0/storage/remote/otlptranslator),
[requests](https://github.com/prometheus/prometheus/blob/v3.17.0/storage/remote/write_otlp_handler.go) and
[samples](https://github.com/prometheus/prometheus/blob/v3.17.0/tsdb/head_append.go).
