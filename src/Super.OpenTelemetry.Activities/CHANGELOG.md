# M.Super.OpenTelemetry.Activities

## Unreleased

- Send the messages of Log Message activities as [log records](https://github.com/marius-bughiu/super-activities/blob/main/docs/logs.md) with
  their level and the trace and span that they belong to. This is off by default, because messages can hold personal data. They pass
  the redaction rules first. New settings are **Send log messages** and **Minimum log level**. The new code is `SUPER-D057`.
- Send [metrics](https://github.com/marius-bughiu/super-activities/blob/main/docs/metrics.md) of activities, faults, jobs, queue
  transactions and retries. They are on by default and go to `v1/metrics` below the same address. The preset decides between
  cumulative and delta values. Many short jobs share a few identities in the backend instead of adding series for each job.
  New settings are **Send metrics**, **Metric temporality**, **Metric series limit** and **Queue names in metrics**.
- Record values of your own with **Record Metric** and **Increment Counter**.
- `OTEL_TRACES_EXPORTER=none` turns off traces only. Metrics still leave. Set `OTEL_METRICS_EXPORTER=none` or **Send metrics** to
  False as well if you used this variable to turn off the whole exporter.
- The preset **Prometheus** sends metrics now. New codes are `SUPER-D046` and `SUPER-D047`.
- The job span names the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md). `OTEL_SDK_DISABLED` and
  `OTEL_TRACES_EXPORTER` do not turn off an exporter that the policy requires.
- Select a [preset](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry-backends.md) for the
  OpenTelemetry Collector, Azure Monitor, Datadog, Grafana Cloud, Honeycomb, New Relic, Dynatrace, Elastic, Splunk
  Observability, Sentry or Prometheus. It supplies the path, the header for the key and fixed headers. The new settings are
  **Preset** and **API key asset**, or `SUPER_OPENTELEMETRY_PRESET` and `SUPER_OPENTELEMETRY_API_KEY`. All other settings and
  variables win over the preset. Nothing changes without one.
- Add your own spans with [Start Span, Add Span Attributes, Add Span Event and Record Exception](https://github.com/marius-bughiu/super-activities/blob/main/docs/custom-spans.md).
  They work with every destination for spans, also with Application Insights alone. A failed body gives the span the
  status Error and the exception continues unchanged. Stack traces are never sent. A workflow that contains one of
  them records Activity hierarchy and Activity faults for its trace without a selection.
- The job span has the [run summary](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-summary.md) if the project
  also has M.Super.Diagnostics.Activities. Its counts are integer attributes.
- Continue the [trace of the job's caller](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md)
  and send no spans if the caller does not record it. Export the container of a queue item as
  a consumer span with a link to the job that added the item.
- Send one job span for each part of a [suspended job](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry.md#suspended-jobs),
  with the number of the part and a link to the one before it. Only the last part has an outcome.
- Send one [trace per job](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry.md)
  over OTLP/HTTP. The job is the root span and the activities that your rules select are
  the spans below it. Failed activities have the status Error. With Activity faults the
  source of a failure also has an exception event. Activities that never ran have no span
  unless one of their inputs was evaluated or failed.
- Read the standard `OTEL_EXPORTER_OTLP_*`, `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES`
  and `OTEL_SDK_DISABLED` variables. They win over project settings.
- Wait for unsent spans at the end of each workflow instance that Super attaches to,
  5 seconds at most by default. An unavailable collector never changes the result of the job.
- Leave out argument values and exception messages unless you enable them. Refuse plain
  HTTP to another computer unless an operator allows it. Never send a request for a loopback
  address through a proxy.
- Encode OTLP in the package. No OpenTelemetry, protobuf or gRPC library is loaded into the
  Robot. See the [decision](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry-exporter.md).
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.OpenTelemetry.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
