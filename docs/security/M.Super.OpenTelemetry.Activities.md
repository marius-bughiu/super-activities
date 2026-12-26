# M.Super.OpenTelemetry.Activities

This package sends the [trace](../opentelemetry.md) and the [metrics](../metrics.md) of a job to a collector or backend of yours, and its [log messages](../logs.md) if you turn them on. It sends nothing until
someone sets an address or a preset that has one.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The address in `Super.OpenTelemetry.Endpoint`, or else in `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` or `OTEL_EXPORTER_OTLP_ENDPOINT` | A run with Super Initialize ends steps, or a step uses the span activities | [Spans](#data) and the headers |
| The same address, or the one in `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT` | A run with Super Initialize ends, is suspended or takes longer than a minute. Not if `Super.OpenTelemetry.Metrics` is `false` | [Metrics](#data) and the headers |
| The same address, or the one in `OTEL_EXPORTER_OTLP_LOGS_ENDPOINT` | A **Log Message** activity ends in a run with Super Initialize. Only if `Super.OpenTelemetry.Logs` is `true` | [Log messages](#data) and the headers |
| `http://localhost:4318` | The project chose the preset **OpenTelemetry Collector** and no address is set | The same |
| The same address | A workflow runs [Check Super Connections](../outbound-http.md#check-the-connection-on-demand) | A HEAD request without spans or headers |

- An `http://` address is refused unless it is on the same computer or the operator sets `SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP=true`.
- Requests use the [network settings](../outbound-http.md), and redirects are refused. A request to the same computer never uses a proxy.
- The other [presets](../opentelemetry-backends.md) have no address of their own. Super fixes only the path and the header for the key.
- The package has its own sender and does not contain the OpenTelemetry SDK. So it makes no other requests.
- The standard variables that start with `OTEL_EXPORTER_OTLP_TRACES_`, `OTEL_EXPORTER_OTLP_METRICS_` or `OTEL_EXPORTER_OTLP_LOGS_` win over the ones that start with `OTEL_EXPORTER_OTLP_`. They can also
  set the time limit and the compression. The ones for certificates are ignored with a warning.

## Data

One span for the job and one for each selected activity, encoded as OTLP. The [telemetry conventions](../telemetry/1.2.0.md)
describe each field. In short:

- names, classes, IDs, states and times of activities, the workflow file name, and the type of an exception
- process name and version, job key, **machine name**, and the folder, Robot, tenant and organization labels that you enter
- the attributes in `SUPER_OPENTELEMETRY_RESOURCE_ATTRIBUTES` and `OTEL_RESOURCE_ATTRIBUTES`, and the attributes and events that the
  author adds
- the totals of the [run summary](M.Super.Diagnostics.Activities.md#data) and of the [AI usage](../ai-usage.md) if these packages are installed
- the ID, version and hash of a [signed policy](../signed-policy.md)
- for **Link Trace From Item** the trace and span ID of the job that added each item, and the **queue name** and **item ID** if the author entered them.
  They leave the Robot also without **Capture arguments**.
- the [`tracestate`](M.Super.Extensions.md#data) of the caller and of a linked job. **No redaction rule filters this text.**
- **argument values** only with **Capture arguments**, and exception messages only with **Capture exception messages**. Both are off by default.

Metrics are totals of a run: counts, durations and the values that the author records. Their attributes are the class and state of
activities, the type of an exception, the workflow file name, the outcome, **names of queues** and what the author adds. They
carry the process, the machine and the labels above, but no job key and no display name. `Super.OpenTelemetry.MetricQueues` limits
the names of queues.

**Log messages are free text and can hold personal data.** They are off by default, and `OTEL_LOGS_EXPORTER=otlp` alone does not turn them on.
Each one has its level, the ID and display name of its activity and all fields of the trace above, with the job key. Whatever hides the
arguments of an activity hides its message. If the workflow logs an exception, its message leaves too. `Super.OpenTelemetry.MinimumLogLevel` sets the lowest level.
A [signed policy](../signed-policy.md) can keep messages off with `"Super.OpenTelemetry.Logs": false`.

It never sends a stack trace. All other text passes the [redaction rules](../telemetry-capture.md), which can miss personal data.

## Local files

Metrics use up to 64 small files in `SuperActivities/MetricSlots` in the local application data of the user who runs the job. Each
holds a random number and a time, and [names the source of the metrics](../metrics-identity.md). They contain no data of a job and can be
deleted when no job runs. Without access to the folder a run uses a random number.

If you configure `service.instance.id`, metrics also carry a 32-bit checksum of the path of this folder. The path usually contains
the name of the Windows user. Someone who can guess the path can confirm it with the checksum.

Unsent spans, metrics and log messages are lost. The table of presets, `Super.OpenTelemetry.Activities.Resources.Presets.json`, is inside the DLL and not on the disk.

## Secrets

Headers and the API key can only come from the environment, from an asset or from **Credentials** on Super Initialize:

- `SUPER_OPENTELEMETRY_HEADERS`, or else `OTEL_EXPORTER_OTLP_TRACES_HEADERS` or `OTEL_EXPORTER_OTLP_HEADERS`
- `SUPER_OPENTELEMETRY_API_KEY` for a preset

Super ignores a value that is written in Studio or in the machine file, and no message contains one. **The headers go to
whatever address is in effect.** A project can change the address, so set both in the environment if the operator supplies the
key.

## Permissions

The account that runs the job, with write access to its own local application data. At the backend, a key that can only write telemetry.

## Cryptography

TLS for the connection, from [M.Super.Extensions.Core](M.Super.Extensions.Core.md#cryptography). Nothing of its own.

## When it fails

It fails open. The job continues and spans, metrics or log messages can be lost. A wrong address, preset or header turns the package off for the run
with one warning, `SUPER-D021`. The end of a run waits for delivery up to **Flush timeout**.

To turn it off, set `SUPER_DISABLED_EXTENSIONS=Super.OpenTelemetry.Activities.OpenTelemetryExtension`. The variable
`OTEL_SDK_DISABLED=true` does the same. `OTEL_TRACES_EXPORTER=none`, `OTEL_METRICS_EXPORTER=none` and `OTEL_LOGS_EXPORTER=none` turn off one of the three. The package also reads `OTEL_SERVICE_NAME` and
`OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN`. They change names and the form of exceptions, not the address. `OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE` and
`OTEL_METRIC_EXPORT_INTERVAL` change the form and the interval of metrics.
