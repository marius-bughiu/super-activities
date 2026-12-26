# Metrics of jobs, activities and queue transactions

**M.Super.OpenTelemetry.Activities** counts and times what a job does and sends the totals to any backend that accepts OTLP
metrics. Use metrics for trends and alerts over many jobs, such as the failure rate of a queue. Use the
[trace](opentelemetry.md) of a job to find out what happened in it.

## Send the first metrics

1. Set up the exporter as in the [OpenTelemetry guide](opentelemetry.md#send-a-first-trace). Metrics go to `v1/metrics` below
   the same address. They are on by default.
2. For a hosted backend or Prometheus, select its [preset](opentelemetry-backends.md). It decides whether values are
   [cumulative or delta](#temporality).
3. Run the process and look for `io.github.marius_bughiu.super.job.duration` in the backend.

The [sample](../samples/metrics/README.md) shows the metrics of a small workflow.

## What Super measures

Every name has the prefix `io.github.marius_bughiu.super.`, as in all [Super telemetry](telemetry/1.2.0.md#metrics). So
`activity.duration` below is what issue lists and dashboards may call `super.activity.duration`.

| Metric | Kind and unit | Attributes |
| --- | --- | --- |
| `activity.duration` | Histogram, `s` | `activity.type`, `activity.state`, `workflow.file` |
| `activity.faults` | Counter, `{fault}` | `error.type`, `activity.type`, `fault.kind`, `fault.handled` |
| `job.duration` | Histogram, `s` | `run.outcome`, `workflow.file` |
| `transaction.duration` | Histogram, `s` | `messaging.destination.name`, `transaction.status`, `transaction.exception_type` |
| `transactions.completed` | Counter, `{transaction}` | The same as above |
| `retry.attempts` | Counter, `{attempt}` | `activity.type` of the scope, `retry.repeated` |

`error.type` and `messaging.destination.name` have no prefix, because OpenTelemetry defines them.

- **Activities.** Each activity of a workflow file counts once when it ends, containers included. Inner parts of other
  activities and activities that never ran do not count. The time of a container includes its steps, so do not add up
  different types.
- **Faults.** An exception counts where it starts, also if a **Try Catch** handles it. Select **Activity faults** on Super
  Initialize for this metric. Without it, use `activity.duration` with the state `Faulted`.
- **Jobs.** The time from the first to the last activity. Each part of a [suspended job](opentelemetry.md#suspended-jobs) counts
  on its own, with the outcome `Suspended` except for the last one. An isolated workflow never counts as a job. A workflow that
  runs as its own instance in the same process does not count while Super is active in its caller. Without Super in the caller each
  of them counts, so run Super Initialize in the main workflow.
- **Transactions.** A transaction counts when **Set Transaction Status** ends, under the same rules as in the
  [run summary](run-summary.md#transactions). Its duration starts when **Get Transaction Item** ends. There is no duration if
  the item came from another activity, such as a queue trigger, from an isolated workflow or from an earlier part of a
  suspended job. Both activities can be in different workflow files that pass the same item object.
- **Retries.** Attempts of UiPath's **Retry Scope** and of [Retry With Backoff](../src/Super.Activities). The attribute
  `retry.repeated` is `false` for the first attempt. Super recognizes an attempt by the start of the scope's body and uses no
  private members. **Retry Scope** and the two queue activities are [not checked on a Robot yet](robot-compatibility.md#verify-metrics).

Metrics count every activity. The [volume policy](volume-control.md) and the capture levels `Summary` and `Errors` do not
change them. An activity at the level `Off` is [left out](capture-level.md) of all metrics.

## Record your own values

| Activity | Purpose |
| --- | --- |
| **Record Metric** | A value. **Histogram** counts and adds values and keeps their distribution. **Gauge** keeps the latest value. |
| **Increment Counter** | Adds to a sum, such as processed pages |

- **Name.** Enter fixed text such as `invoice.amount`. It starts with a letter and has up to 255 letters, digits, dots,
  hyphens, slashes and underscores. The prefixes `io.github.marius_bughiu.super.`, `uipath.` and `otel.` are reserved.
- **Unit.** Optional [UCUM code](https://opentelemetry.io/docs/specs/semconv/general/metrics/#instrument-units) such as `s`,
  `By` or `{page}`. The first use of a name in a job fixes its unit and its kind.
- **Attributes.** Up to 16. Names and values follow the rules for [spans](custom-spans.md#choose-names-and-values), and the
  redaction policy and the rules for credentials apply. Every combination of values is a series, so use values that repeat, such as a country. An
  invoice number belongs on a span.
- **Credentials that the job reads later.** A value that still waits with such a credential in an attribute moves to the
  overflow series of its metric. A metric whose name repeats the credential is not sent.

A histogram with the unit `s` has limits from 10 milliseconds to 2 hours. All others have the default limits of
OpenTelemetry, from 0 to 10,000. Percentiles above the last limit are not exact.

Studio reports a wrong name. At run time a wrong value or a run without a destination gives one warning with `SUPER-D047`,
and the workflow continues.

In a [coded workflow](coded-workflows.md), use the same functions on `SuperCode`:

```csharp
SuperCode.RecordMetric("invoice.amount", 129.95, "EUR");
SuperCode.RecordMetric("invoice.backlog", 17, "{invoice}", MetricInstrument.Gauge);
SuperCode.IncrementCounter("invoice.pages", 3, "{page}", new Dictionary<string, object?> { ["country"] = "RO" });
```

These values reach the OpenTelemetry exporter only. Application Insights gets its data from its own exporter, which has
[no `customMetrics` for them](#what-is-left-out).

## Which job a value belongs to

Metrics carry the resource of the job, such as the process, its version, the machine, the folder and your own
[resource attributes](opentelemetry.md#name-the-service). Two fields differ from the trace, because a value of its own for each
job would create new series for each job:

- `job.key` is missing. To find the jobs behind a number, look for traces of the same process and time.
- `service.instance.id` names one of a few places on the computer instead of the job, such as `ROBOT-07-3f2a9c1e`. Jobs that
  run one after another use the same place. Jobs that run at the same time use different ones, so their numbers never
  mix. The [decision](metrics-identity.md) explains this.

The places are small files in the local application data of the user who runs the job. A workflow that runs as its own
instance with its own Super Initialize takes a place, too.

If you set `service.instance.id` yourself, Super adds a checksum of that folder and the number of the place, as in
`robot-7-9f2c41aa-0`. The checksum keeps users of one computer apart. Choose a value that no other computer has. In containers
with a new file system for each job every job gets a new identity. Set `service.instance.id` there to a value that only one
container has at a time. The added part stays the same if the user and the path stay the same.

## Temporality

A **cumulative** value is the total since the start of a series. A **delta** value is what was added since the last one.
Backends that need the other kind can lose the data without an error.

| Preset | Temporality | Source |
| --- | --- | --- |
| Azure Monitor | Delta | [Microsoft](https://learn.microsoft.com/en-us/azure/azure-monitor/containers/opentelemetry-protocol-ingestion) |
| Datadog | Delta | [Datadog](https://docs.datadoghq.com/opentelemetry/setup/otlp_ingest/metrics/) |
| Dynatrace | Delta | [Dynatrace](https://docs.dynatrace.com/docs/ingest-from/opentelemetry/otlp-api) |
| Elastic, New Relic, Splunk Observability | Delta | See the [backend guide](opentelemetry-backends.md#backends) |
| Grafana Cloud, Prometheus | Cumulative | See the [backend guide](opentelemetry-backends.md#backends) |
| Generic OTLP, OpenTelemetry Collector, Honeycomb | Cumulative | They take both. This is the [default of OpenTelemetry](https://opentelemetry.io/docs/specs/otel/metrics/sdk_exporters/otlp/#additional-environment-variable-configuration). |
| Sentry | None | It takes no metrics |

Set **Metric temporality** or `OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE` if a Collector in between passes the data
to a backend that needs delta. The preset is then the Collector, which does not know the backend.

Azure Monitor recommends exponential histograms for its own views. Super sends histograms with fixed limits, which every
backend above accepts. How Azure stores them is [unverified](robot-compatibility.md#verify-metrics).

## Prometheus

| Setup | Works | What to do |
| --- | --- | --- |
| Prometheus 3 without a Collector | Yes | Start it with `--web.enable-otlp-receiver` and use the preset **Prometheus**. No feature flag is needed. |
| Collector that pushes with `otlp_http` to that receiver or with `prometheusremotewrite` | Yes | Keep the cumulative default. For `otlp_http` set `sending_queue.num_consumers` to 1, because [the default of 10](https://github.com/open-telemetry/opentelemetry-collector/tree/main/exporter/exporterhelper#configuration) can change the order. |
| Collector with the `prometheus` exporter, which Prometheus scrapes | No | Let the Collector push instead. See below. |
| Several Collectors behind a load balancer | Partly | They can change the order. Allow [late samples](https://prometheus.io/docs/prometheus/latest/configuration/configuration/#tsdb) in Prometheus with `out_of_order_time_window`. |

Only `service.name` and `service.instance.id` become the labels `job` and `instance`. The others are on `target_info`, or
become labels with [`promote_resource_attributes`](https://prometheus.io/docs/guides/opentelemetry/). Promote only
attributes with few values.

**Do not let Prometheus scrape the values of jobs from a Collector.** The sums would be too low:

- With cumulative values, only the last one before each scrape is visible. A job that ends with the same total as the one before it
  looks as if nothing happened.
- With delta values and the processor `delta_to_cumulative`, the Collector forgets a series after five minutes without a value
  ([`max_stale`](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/v0.167.0/processor/deltatocumulativeprocessor#configuration)),
  and the exporter hides it after five minutes
  ([`metric_expiration`](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/v0.167.0/exporter/prometheusexporter#getting-started)).
  A process that handles one transaction every ten minutes then shows 1 again and again, and `increase` finds no change. Longer times
  help only until the Collector restarts, and the first value of each series is still lost.

Automated tests apply the rules of Prometheus to 21 jobs, some of them at the same time, to failed and repeated requests and to an
export of several requests. They compare the sums and the number of series. A
[CI check with the real Prometheus](../tools/integration/README.md#prometheus) passed on
2026-12-26. No setup with a Collector was tested.

## Queries

These are for Prometheus 3.17. Replace the dots of a name with underscores. The unit `s` becomes `_seconds`, and a counter ends
in `_total`.

`increase` with `anchored` gives the exact difference, because Super sends a zero before the first value. It is
[on by default](https://prometheus.io/docs/prometheus/latest/feature_flags/) in this version. Without `anchored`
Prometheus extrapolates and shows too much if few jobs run in the time range.

95th percentile of the duration of each activity type in the last day:

```promql
histogram_quantile(0.95, sum by (le, io_github_marius_bughiu_super_activity_type) (
  increase(io_github_marius_bughiu_super_activity_duration_seconds_bucket{job="Invoice import"}[1d] anchored)))
```

Share of failed activities per type:

```promql
sum by (io_github_marius_bughiu_super_activity_type) (increase(io_github_marius_bughiu_super_activity_duration_seconds_count{io_github_marius_bughiu_super_activity_state="Faulted"}[1d] anchored))
/ sum by (io_github_marius_bughiu_super_activity_type) (increase(io_github_marius_bughiu_super_activity_duration_seconds_count[1d] anchored))
```

Transactions per hour, by queue and status:

```promql
sum by (messaging_destination_name, io_github_marius_bughiu_super_transaction_status) (
  increase(io_github_marius_bughiu_super_transactions_completed_total[1h] anchored))
```

The highest backlog that jobs reported in the last hour:

```promql
max by (job) (last_over_time(invoice_backlog[1h]))
```

This is not always the newest value. A gauge has one value for each [place](#which-job-a-value-belongs-to). If two jobs ran at the
same time, the second place keeps its old value until a job uses it again. Select a time range that is only a little longer than the time
between two jobs, and let one process report the gauge that never runs twice at the same time. Without `last_over_time` a gauge is
visible for five minutes after its last value.

In a backend with delta values, add up the values of the time range, such as `sum:...as_count()` in Datadog.

## Limits and costs

Backends charge by the number of series or data points. One series is one combination of attribute values.

| Limit for each run | Value | Beyond it |
| --- | --- | --- |
| Series of one metric | 200, **Metric series limit** changes it to 10 to 2,000 | One series with the attribute `otel.metric.overflow` |
| Different values of one attribute in one metric | 100 | The same |
| Attributes of one value | 16 | The same |
| Names of metrics | 64 | Ignored, with `SUPER-D047` |

The sums stay correct with an overflow, only their division is lost. Super then writes one line with `SUPER-D046`. The memory
does not depend on the number of activities. A job with a million activities needs as much as one with a thousand of the same types.

- A histogram is 18 series in Prometheus. A process with 20 activity types that all succeed therefore has about 360 series for
  `activity.duration`, multiplied by the number of its jobs that run at the same time on each computer and user.
- Super leaves out job keys, activity IDs and display names, because their values never end. Queue names and file names are
  few in most projects. If your queue names contain customer names, list the allowed ones in **Queue names in metrics**.
  Others appear as `_OTHER`.
- **Workflow file** is the file that the job started, not the file of the activity. Super does not know the latter.

## When values leave

A run sends its metrics at its end and before a suspension, within the same **Flush timeout** as its spans. A longer run
also sends once a minute when an activity ends or a value is recorded. `OTEL_METRIC_EXPORT_INTERVAL` changes the interval in
milliseconds. There is no timer, so a job that waits in one activity sends nothing during that time.

If a request fails, the next one of the same run has its cumulative values and gauges again, also if the backend stored them and
only the answer was lost. Delta values in a failed request are lost. So is what the last request of a run has, if it fails until the time limit.
If the process ends abruptly, the values since the last interval are lost.

## Settings

| Project setting | Variables, highest first | Default |
| --- | --- | --- |
| Send metrics | `SUPER_OPENTELEMETRY_METRICS`. `OTEL_METRICS_EXPORTER` without `otlp` turns metrics off too. | true |
| Metric temporality | `SUPER_OPENTELEMETRY_METRIC_TEMPORALITY`, `OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE` | From the preset |
| Metric series limit | `SUPER_OPENTELEMETRY_METRIC_SERIES_LIMIT` | 200 |
| Queue names in metrics | `SUPER_OPENTELEMETRY_METRIC_QUEUES` | All |

The [other settings](opentelemetry.md#settings) apply to both signals. For metrics, the variables with `METRICS` in the place of `TRACES`
win, such as `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT`. `SUPER_DISABLED`, `SUPER_DISABLED_EXTENSIONS`, `OTEL_SDK_DISABLED` and
**Enabled** turn off traces and metrics. If the caller of a job does not record its trace, metrics still leave.

## What UiPath already offers

Use these first if they answer your question. They need no package in the process.

- [Insights](https://docs.uipath.com/insights/automation-cloud/latest/user-guide/queues-embedded) has dashboards for jobs and
  queues. For queues it shows counts, the success rate and the average and median duration.
- [Data Export](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/data-export) of Automation Cloud
  streams Orchestrator events to other systems. They include the states of jobs and queue items.

Super adds what these do not describe: the duration of single activity types, faults by exception, retries, percentiles and
your own values, next to the metrics of your other systems. For an official count of transactions, use Orchestrator. Super
counts what the workflow did, and does not know if Orchestrator accepted it.

## What is left out

- **Exponential histograms.** Splunk Observability does not take them, and Dynatrace drops their buckets.
- **Links from a value to a trace** (exemplars).
- **`customMetrics` in Application Insights.** [That exporter](app-insights-exporter.md) of Microsoft sends spans and events here.
  Metrics would need its metric exporter with a second provider, its own wait at the end of a job and an identity for each
  job. The interface in Extensions that delivers the values is ready for it. Until then use Track Event with a number, or
  [attributes of a span](custom-spans.md).
- **Services of coded workflows.** A call of `system.SetTransactionStatus` is not visible to Super.
