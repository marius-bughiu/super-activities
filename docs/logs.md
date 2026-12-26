# Connect log messages with traces

**M.Super.OpenTelemetry.Activities** can send the messages of **Log Message** activities to your backend. Each message has the trace ID
and the span ID of the place that wrote it. In a backend that connects logs and traces you can open the messages of a slow or failed step
from its span, and the span from a message.

**Log messages are off by default**, because their free text can hold personal data. The Robot log and Orchestrator do not change.

## Send the first messages

1. Set up the exporter as in the [OpenTelemetry guide](opentelemetry.md#send-a-first-trace). Messages go to `v1/logs` below the same
   address.
2. Set **Project Settings → OpenTelemetry → Send log messages** to **True**, or `SUPER_OPENTELEMETRY_LOGS=true` for the job.
3. If the project has [activity rules](activity-rules.md), add one that allows the message. See [below](#private-data).
4. Run a workflow with a **Log Message** at the level **Info** after Super Initialize and look for its text in the logs of the backend.

## What a record contains

| Field of OTLP | Value |
| --- | --- |
| `body` | The message after redaction, as text. A longer one is cut at the limit of the [redaction policy](redaction-policy.md), 1,024 characters by default. |
| `severity_number`, `severity_text` | The level. See the next table. |
| `time_unix_nano`, `observed_time_unix_nano` | The end of the Log Message activity |
| `trace_id`, `span_id`, `flags` | The trace of the job and [one of its spans](#which-span-a-message-names) |
| `attributes` | ID, instance ID and display name of the activity, and the workflow file that the job started. The [conventions](telemetry/1.2.0.md#log-messages) list the names. |

The resource, such as the process, the job key and the machine, is the same as in the [trace](opentelemetry.md#name-the-service).

| Level in Log Message | `severity_text` | `severity_number` |
| --- | --- | --- |
| Trace | `Trace` | 1 |
| Info | `Info` | 9 |
| Warn | `Warn` | 13 |
| Error | `Error` | 17 |
| Fatal | `Fatal` | 21 |

The numbers come from the [log data model](https://opentelemetry.io/docs/specs/otel/logs/data-model/#field-severitynumber) of OpenTelemetry.
A message without a level has neither field. Super treats it as Info when it compares it with **Minimum log level**.

## Which span a message names

A message names a span that is in the trace:

- With `successPercent` 100 in the [volume policy](volume-control.md) this is the span of the Log Message activity itself. If the policy
  or a rule leaves that activity out, it is the nearest activity around it that has a span.
- With the default policy Super decides at the end of the job which activities get a span. A message leaves before that. It names the nearest
  [Start Span](custom-spans.md) around it, or else the job span. The attributes still name the activity.
- A Start Span that a message names is sent even if the job has already used up `perJob` or `perMinute` for its activities.
- If the job sends no traces, for example with `OTEL_TRACES_EXPORTER=none`, a message has a trace ID but no span ID. If a caller started
  the job with a [trace context](trace-context.md), the message names the span of the caller.

If a caller does not record its trace, Super sends no spans for the job, but messages still leave. Their `flags` say that the trace is
not recorded.

## Which messages leave

- **Only the activity Log Message.** Lines that the Robot writes itself, messages of **Write Line** and calls of `Log` in a coded workflow
  are not sent. Super reads the activity and not the Robot log.
- **Only after Super Initialize**, and only in the workflow instance that it runs in. See [other workflows](opentelemetry.md#read-a-trace).
- **At or above the minimum level.** The default is Info. The logging level of the Robot does not matter.
- **No sampling.** A short successful job sends all its messages, although it sends only some of its spans. The type and depth filters of the
  volume policy apply. So do its numbers `perJob` and `perMinute`, 10,000 and 5,000 by default. Super counts messages apart from
  activities and writes one warning with `SUPER-D057` when it starts to leave messages out. Empty messages do not count.

A Log Message that fails, for example because its expression throws an exception, sends no message. Neither does one with an empty text.

## Private data

Super filters each message like an argument value. The [redaction policy](redaction-policy.md) removes what it recognizes, such as card
numbers and passwords in JSON. Random digits of an ID can look like a card number. Super then masks a part of the ID.
A message that repeats a credential from Super's own settings reads `Configuration details withheld.` A
[secret that the workflow read](secret-masking.md), such as a password from **Get Credential**, becomes `[redacted:secret]` in it.
**No filter recognizes everything.** A name, an address or an order number in a sentence leaves the Robot. Read your messages before you turn
this on.

Whatever hides the arguments of an activity also hides its message:

- **Private** on the Log Message or on a container around it, and the other [capture rules](telemetry-capture.md).
- A [capture level](capture-level.md) below `Span+Arguments`, and the limit of the machine or of a signed policy.
- **Activity rules.** As soon as a project has rules, a message needs one that lists it. The same applies with `allowListOnly` in the
  redaction policy.

  ```json
  [{ "type": "UiPath.Core.Activities.LogMessage", "arguments": ["Message"] }]
  ```

- `Message` in the list of sensitive names.

A workflow that logs an exception sends its type and message, also without **Capture exception messages** and also if the exception comes from a private
activity. A sensitive type keeps its marker. A table gives only its number of rows and the names of its columns.

**Capture arguments** is not necessary. Turn it on only if you also want other values on the spans.

## Settings

| Project setting | Variables, highest first | Default |
| --- | --- | --- |
| Send log messages | `SUPER_OPENTELEMETRY_LOGS`. `OTEL_LOGS_EXPORTER` without `otlp`, such as `none`, turns messages off too. | false |
| Minimum log level | `SUPER_OPENTELEMETRY_MINIMUM_LOG_LEVEL` | Info |

`OTEL_LOGS_EXPORTER=otlp` alone does not turn messages on, because a variable for the whole computer says nothing about the data in one
process. A [signed policy](signed-policy.md) with `"Super.OpenTelemetry.Logs": false` keeps messages off whatever a project or a variable says.
If **Minimum log level** has an unknown value, no messages leave and `SUPER-D021` says so. A typing error then never sends more than
you intended.

The [other settings](opentelemetry.md#settings) apply to all signals. For messages, the variables with `LOGS` in the place of `TRACES` win, such as
`OTEL_EXPORTER_OTLP_LOGS_ENDPOINT`. `SUPER_DISABLED`, `SUPER_DISABLED_EXTENSIONS`, `OTEL_SDK_DISABLED` and **Enabled** turn off everything.

## Delivery

Messages follow the [delivery rules of the spans](opentelemetry.md#delivery-and-the-end-of-a-job). They leave in the background, once a second
or in batches of up to 512. Their queue holds 4,096 messages and drops new ones when it is full. At its end a run waits for spans, metrics
and messages together, no longer than **Flush timeout**.
[Get Super Status](diagnostics.md) lists the queue as `OpenTelemetryLogs`.

Splunk Observability and Prometheus take no logs over OTLP. With their [presets](opentelemetry-backends.md) Super sends no messages and says
so with `SUPER-D021`. Send logs through a Collector instead.

## What is left out

- **Exceptions as log records.** Super sends an exception as an [event of a span](opentelemetry.md#read-a-trace).
- **The Robot log.** To send all of it, use the logging target of the Robot or a Collector that reads its files. These records have no span.
- **Application Insights.** That exporter does not send Log Message output. Azure Monitor gets the messages through a
  [Collector](opentelemetry-backends.md#azure-monitor).

## What is verified

The [tests](../tests/Super.OpenTelemetry.Activities.Tests/LogTests.cs) run workflows on .NET 8 and .NET 10 with a copy of the Log Message
activity that has the same name and arguments. They decode each request with Google's protobuf reader. A
[CI check](../tools/integration/README.md) with the official Collector compares one message with its span. The names of the activity and its
levels were read from UiPath.System.Activities 24.10, 26.10 and 26.12. Runs on a Robot and against hosted backends are
[not verified yet](robot-compatibility.md#verify-log-messages).
