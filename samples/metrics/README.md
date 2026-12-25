# Send metrics of a job

[Main.xaml](Main.xaml) is a Visual Basic entry workflow without external systems. It records the amounts of three
invoices, counts their pages and handles one failure. Super adds the durations and the failure without your help.

## Run it

1. Create a test process in Studio with Visual Basic expressions. Install `M.Super.OpenTelemetry.Activities` and use
   **Main.xaml** as the entry point.
2. Start a backend for metrics. For a Prometheus on your computer, start it with `--web.enable-otlp-receiver`, set
   **Project Settings → OpenTelemetry → Preset** to **Prometheus** and **Endpoint** to
   `http://127.0.0.1:9090/api/v1/otlp`. For a collector, follow the [first sample](../opentelemetry/README.md#run-it).
3. Run the process twice. Then open `http://127.0.0.1:9090` and try the [queries](../../docs/metrics.md#queries).

## What one job sends

The names of Super's own metrics have the prefix `io.github.marius_bughiu.super.`

| Metric | Kind | Values | Attributes |
| --- | --- | --- | --- |
| `invoice.backlog` | Gauge | 17 | None |
| `invoice.amount` | Histogram | 2 values with the sum 142.45 | `invoice.large` is `false` |
| `invoice.amount` | Histogram | 1 value with the sum 870 | `invoice.large` is `true` |
| `invoice.pages` | Counter | 6 | None |
| `activity.faults` | Counter | 1 | `error.type` is `System.TimeoutException`, `fault.handled` is `true` |
| `activity.duration` | Histogram | 4 values for `WriteLine`, 1 for `Throw`, and so on | `activity.type`, `activity.state`, `workflow.file` |
| `job.duration` | Histogram | 1 value | `run.outcome` is `Closed`, `workflow.file` |

The [test](../../tests/Super.OpenTelemetry.Activities.Tests/MetricSampleTests.cs) runs the workflow without a Robot and
compares the result with this table. A run in Studio is not verified yet.
