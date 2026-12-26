![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.OpenTelemetry.Activities

Send each UiPath job as a trace and its metrics to an OpenTelemetry collector or backend. The job is the
root span. Its activities are the spans below it, nested as in the workflow. The package
sends OTLP over HTTP and does not load the OpenTelemetry SDK into the Robot.

## Send a first trace

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) and install
   **M.Super.OpenTelemetry.Activities** directly in a Windows or cross-platform project.
   NuGet restores M.Super.Extensions.
2. Place **Super Initialize** first in the entry workflow. Under **Additional events**, select
   **Activity hierarchy** and **Activity faults**.
3. Set **Project Settings → OpenTelemetry → Endpoint** to the base address of your collector,
   such as `http://127.0.0.1:4318`. Without an address the exporter warns once and sends nothing.
4. Run the process. Look for `OpenTelemetry` in `sinks` on the Robot's startup line and for a
   trace with the name of the process.

The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/opentelemetry)
has a small workflow, a command that starts a collector and the trace to expect.

## Configure a published process

The standard variables of the job win over project settings. With **Robot 25.10 or later**, enter them
in the **Environment Configuration** of the process in Orchestrator. Store headers with an API key in a
secret asset.

```text
OTEL_EXPORTER_OTLP_ENDPOINT=https://collector.example.org:4318
OTEL_EXPORTER_OTLP_HEADERS=%ASSETS/OtlpHeaders%
OTEL_SERVICE_NAME=invoice-import
OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=test
```

For a hosted backend, a [preset](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry-backends.md)
supplies the path and the header. You enter the address that the backend shows and the key alone. There are presets for the
OpenTelemetry Collector, Azure Monitor through a Collector, Datadog, Grafana Cloud, Honeycomb, New Relic, Dynatrace,
Elastic, Splunk Observability, Sentry and Prometheus.

```text
SUPER_OPENTELEMETRY_PRESET=Honeycomb
SUPER_OPENTELEMETRY_ENDPOINT=https://api.honeycomb.io
SUPER_OPENTELEMETRY_API_KEY=%ASSETS/OtlpKey%
```

For an older Robot, see [how to use project settings or machine variables](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry.md#supply-an-api-key).

`OTEL_SDK_DISABLED=true` and `SUPER_DISABLED=true` turn the exporter off. Use the collector's HTTP
port. gRPC is not supported. Plain `http` to another computer needs
`SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP=true` on the Robot.

## Know what is sent

A trace holds activity names, types, states and times, the type of an exception, the workflow's
file name, the job key and the host name. Metrics also hold the names of queues. Argument values, exception messages and log messages are separate
options, all off by default. Super filters them, but no filter recognizes every sensitive value.

A failed activity has the status Error. With **Activity faults** it also names the exception. A job
that handles its faults has no status, which means that it did not fail. By default a short
successful job sends its root activity and the ten slowest others.

Each workflow instance that runs Super Initialize waits at its end for unsent spans, 5 seconds at
most by default. An unavailable collector never changes the result of the job. Spans that are still
unsent are lost.

## Add your own spans

Four activities add what only your workflow knows. They also work with M.Super.AppInsights.Activities alone.

- **Start Span** runs its steps within one named span, such as `Process invoice`. If a step fails, the span has
  the status Error and the exception continues unchanged.
- **Add Span Attributes** adds values, such as `invoice.id`, to the current span or to the job.
- **Add Span Event** marks a moment in the current span.
- **Record Exception** notes a caught exception with its type. The message needs **Capture exception
  messages**, and the stack trace is never sent.

Names and values pass the redaction policy. See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/custom-spans.md) and the
[sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/custom-spans).

## Measure jobs, activities and transactions

The same address receives metrics: the duration of activities, jobs and queue transactions, exceptions by type,
transactions by queue and status, and retry attempts. They also count activities that the trace leaves out, except at the capture level `Off`.

- **Record Metric** records a value of your own, such as an amount, as a histogram or a gauge.
- **Increment Counter** adds to a sum, such as processed pages.

Prometheus works with its OTLP receiver and without a series for each job. The preset selects cumulative or delta
values. **Send metrics** in the project settings turns metrics off. See the
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/metrics.md) with example queries and the
[sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/metrics).

## Add log messages

Turn on **Send log messages** in the project settings to send the messages of **Log Message** activities. Each one has its level and the
trace and span that it belongs to. This is off by default, because messages can hold personal data. They pass the redaction policy first,
but no filter recognizes everything. If the project has activity rules, a rule must list the argument `Message`. See the
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/logs.md).

## Connect several jobs

A job continues the trace in its `TRACEPARENT` variable or in its `in_TraceParent` argument. Use
**Inject Trace Context** to pass the trace to an HTTP service, another job or a queue item, and
**Link Trace From Item** in the job that processes the item. See
[how to connect traces](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md).

See the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry.md)
for every setting and the delivery rules. Runs on a Robot, in Studio and
against hosted backends have not been verified yet. The package includes a settings reference
under `content/docs`.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
are available on GitHub.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.OpenTelemetry.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
