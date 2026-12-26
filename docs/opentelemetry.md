# Send job traces to an OpenTelemetry collector

**M.Super.OpenTelemetry.Activities** sends each job as one [trace](https://opentelemetry.io/docs/concepts/signals/traces/).
The job is the root span. Its activities are the spans below it, nested as in the workflow.
Use any collector or backend that accepts OTLP over HTTP. [Presets](opentelemetry-backends.md) help with hosted backends.

**Super Initialize** finds the package through the project's dependencies. Four activities add
[your own spans, attributes and events](custom-spans.md) to the trace. The package also sends
[metrics of activities, jobs and queue transactions](metrics.md) to the same backend. On request it sends
[log messages](logs.md) with the span that they belong to.

## Send a first trace

1. Install `M.Super.OpenTelemetry.Activities` directly in the process.
2. Put **Super Initialize** first in the entry workflow. Under **Additional events** select
   **Activity hierarchy** and **Activity faults**. In XAML this is
   `AdditionalEvents="Hierarchy, Faults"`.
3. Set **Project Settings → OpenTelemetry → Endpoint** to the base address of the collector,
   such as `http://127.0.0.1:4318`.
4. Run the process. The [startup line](diagnostics.md#reading-the-log) in the Robot log lists
   `OpenTelemetry` in `sinks`. Look for a trace with the name of the process.

The [sample](../samples/opentelemetry/README.md) has a small workflow, a command that starts a
collector on your computer and the trace to expect. If you restrict
[extensions](../README.md#how-super-finds-extensions), allow
`Super.OpenTelemetry.Activities.OpenTelemetryExtension`.

## Choose the address

For metrics, replace `TRACES` with `METRICS` and `traces` with `metrics` in this table. For log messages, use `LOGS` and `logs`.

| Where you set it | Address that receives the traces |
| --- | --- |
| `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` | Exactly this URL |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | This URL plus `v1/traces` |
| **Endpoint** or `SUPER_OPENTELEMETRY_ENDPOINT` | This URL plus `v1/traces`, or the path of the [preset](opentelemetry-backends.md#which-value-wins) |

A base address can have a path, such as `https://gateway.example.org/otlp`. Without an address
the exporter stays dormant. It warns once and opens no connection.

- **Protocol.** The exporter supports HTTP with protobuf only. Use the collector's HTTP port,
  usually 4318. It does not support gRPC. If `OTEL_EXPORTER_OTLP_PROTOCOL` is `grpc`, it warns
  once and sends nothing.
- **Encryption.** Use `https`. Plain `http` works for a collector on the same computer if its address
  is `localhost` or a loopback IP such as `127.0.0.1`. Anything sent to another host would be readable
  on the network, so the exporter stays dormant until an operator allows it. Set
  `SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP=true` in the Robot's environment or
  `"Super.OpenTelemetry.AllowPlainHttp": true` in the [machine file](machine-configuration.md).
  Project settings and workflow inputs cannot allow it. Somebody who may
  [set variables for the process](configuration.md#set-variables-in-orchestrator) in Orchestrator can
  allow it, and can also change the address and the headers.
- **Proxy.** Requests follow the [Outbound HTTP](outbound-http.md) profile, which uses the system proxy
  or `HTTP_PROXY` and `HTTPS_PROXY` by default. A request to a loopback address never goes through a
  proxy. For a collector elsewhere in your network that the proxy cannot reach, add its name to
  `NO_PROXY`, or to `bypass` if the profile names a proxy.
- **Certificates.** The Outbound HTTP profile also holds the trusted roots and a client certificate.
  The exporter does not read `OTEL_EXPORTER_OTLP_CERTIFICATE`, `OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE`
  or `OTEL_EXPORTER_OTLP_CLIENT_KEY` and warns if one is set.

## Supply an API key

Hosted backends expect a request header. With a [preset](opentelemetry-backends.md#supply-the-key) you supply only the key in
`SUPER_OPENTELEMETRY_API_KEY`. Without one, supply the whole header. Write headers as `name=value`, separate them with commas
and percent-encode a comma inside a value. With **Robot 25.10 or later**, enter the variables in the
**Environment Configuration** of the process in Orchestrator.

```text
OTEL_EXPORTER_OTLP_ENDPOINT=https://collector.example.org:4318
OTEL_EXPORTER_OTLP_HEADERS=%ASSETS/OtlpHeaders%
```

`OtlpHeaders` is a [secret asset](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-processes)
in the same folder and holds the whole text, such as `x-api-key=...`. Orchestrator hides a value
only if the variable's name ends in a word such as `API_KEY` or `TOKEN`. It would show a key that
you type into `OTEL_EXPORTER_OTLP_HEADERS`.

Older Robots do not support this field. Set **Endpoint** in the project settings and **Headers asset**
to `asset:OtlpHeaders`. Then [pass the asset's value](configuration.md#supply-assets-from-the-workflow)
to Super Initialize in **Credentials** under the name `OtlpHeaders`. You can also set both variables on
the machine. All its processes can then read the key, and the Robot Service
[needs a restart](configuration.md#set-variables-in-orchestrator).

Headers and the API key are credentials. Super accepts them from the environment, from an asset or from
**Credentials** on Super Initialize. The project settings **Headers asset** and **API key asset** accept only
`asset:Name`. Names and values of headers never appear in a log message. An entry that cannot be
used is reported by its position.

## Settings

Variables of the job win over project settings. See [where values come from](configuration.md)
and [how to set variables in Orchestrator](configuration.md#set-variables-in-orchestrator).

| Project setting | Variables, highest first | Default |
| --- | --- | --- |
| Enabled | `SUPER_OPENTELEMETRY_ENABLED` | true |
| Preset | `SUPER_OPENTELEMETRY_PRESET` | [Generic OTLP](opentelemetry-backends.md#generic-otlp) |
| Endpoint | `SUPER_OPENTELEMETRY_ENDPOINT`, `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, `OTEL_EXPORTER_OTLP_ENDPOINT` | None |
| Headers asset | `SUPER_OPENTELEMETRY_HEADERS`, `OTEL_EXPORTER_OTLP_TRACES_HEADERS`, `OTEL_EXPORTER_OTLP_HEADERS` | None |
| API key asset | `SUPER_OPENTELEMETRY_API_KEY` | None. Needs a preset with a key. |
| Compression | `SUPER_OPENTELEMETRY_COMPRESSION`, `OTEL_EXPORTER_OTLP_TRACES_COMPRESSION`, `OTEL_EXPORTER_OTLP_COMPRESSION` | `gzip`, or choose `none` |
| Request timeout (ms) | `SUPER_OPENTELEMETRY_TIMEOUT_MS`, `OTEL_EXPORTER_OTLP_TRACES_TIMEOUT`, `OTEL_EXPORTER_OTLP_TIMEOUT` | 10000 |
| Service name | `SUPER_OPENTELEMETRY_SERVICE_NAME`, `OTEL_SERVICE_NAME` | Process name |
| Resource attributes | `SUPER_OPENTELEMETRY_RESOURCE_ATTRIBUTES`, `OTEL_RESOURCE_ATTRIBUTES` | None |
| Capture arguments | `SUPER_OPENTELEMETRY_CAPTURE_ARGUMENTS` | false |
| Capture exception messages | `SUPER_OPENTELEMETRY_CAPTURE_EXCEPTION_MESSAGES` | false |
| Flush timeout (seconds) | `SUPER_OPENTELEMETRY_FLUSH_TIMEOUT_SECONDS` | 5, from 1 to 30 |

The [settings for metrics](metrics.md#settings) and for [log messages](logs.md#settings) are in their own guides.

An empty `OTEL_*` variable counts as unset. A `SUPER_OPENTELEMETRY_*` variable applies to this
exporter only, so it wins over the standard one. The exporter reads its settings when a job
initializes Super. Start a new job after a change.

Any of these variables turns the exporter off without a warning, for traces, metrics and log messages:

- `SUPER_DISABLED=true`, or `SUPER_DISABLED_EXTENSIONS` with the type name above
- `OTEL_SDK_DISABLED=true`. This also turns [Application Insights](app-insights-transactions.md#limits) off, with a warning

`OTEL_TRACES_EXPORTER` without `otlp` in its list, such as `none`, turns off **traces only**. Metrics still leave.
`OTEL_METRICS_EXPORTER` does the same for metrics, and so does the project setting [Send metrics](metrics.md#settings).
Log messages are off unless you [turn them on](logs.md#settings). `OTEL_LOGS_EXPORTER=none` turns them off again.

`OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN=logs` removes exception events from spans, also those of
[Record Exception](custom-spans.md#record-exception). Their status and
`error.type` stay. Super does not send exceptions as log records, also if [log messages](logs.md) are on. With `logs/dup` or without
the variable, spans keep their exception events.

The sampler (`OTEL_TRACES_SAMPLER`), batch (`OTEL_BSP_*`) and span limit variables have no effect.
Use the [volume policy](#choose-activities) instead.

If a [signed policy](signed-policy.md) requires the exporter, `OTEL_SDK_DISABLED`, `OTEL_TRACES_EXPORTER`,
`OTEL_METRICS_EXPORTER` and `OTEL_LOGS_EXPORTER` have no effect.
`SUPER_DISABLED` and `SUPER_DISABLED_EXTENSIONS` still turn it off.

## Name the service

Backends group traces by `service.name`. It is the process name unless you set **Service name** or
`OTEL_SERVICE_NAME`. Each request also carries the process version, the host name and, for traces, the job key,
plus the folder, Robot, tenant and organization that you enter on Super Initialize. See the
[list of resource fields](telemetry/1.2.0.md#resource-and-correlation-fields).

Set a service name in an application that passes its own exporter to `UseSuperExtensions`. If a span
leaves before Super Initialize has read the job, the whole trace belongs to `unknown_service:` and the
name of the executable. The job key is still added to later spans.

Add your own fields, such as the environment, as `key=value` pairs.

```text
OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=test,service.namespace=finance
```

Percent-encode a comma or an equals sign inside a value. The exporter ignores the whole list if
one pair is malformed. It also ignores names that start with `io.github.marius_bughiu.super.`.
Values leave exactly as you enter them, so keep secrets out.

## Read a trace

The [conventions](telemetry/1.2.0.md#spans) list the name, kind and attributes of each span.
A workflow with [Link Trace From Item](trace-context.md#connect-queue-items) or one of the activities for
[your own spans](custom-spans.md#faults-and-nesting-without-a-selection) always records both event categories below
for the trace.

- **Nesting.** The parent of a span is the nearest activity around it that is also in the trace,
  otherwise the job. Without **Activity hierarchy** the parent comes from the workflow definition.
  It can then be wrong if several instances of the same activity run at once.
- **Your own spans.** [Start Span](custom-spans.md) has the name and kind that you choose. The steps inside
  are its children.
- **Time.** A span starts when its activity or the first of its arguments starts and includes all
  waits.
- **Failure.** A faulted activity has the status Error, and the job does too if nothing handled the
  fault. With **Activity faults**, the activity where the exception started has an `exception` event,
  and the failed spans give the exception's type in `error.type`. Without it there is no event, and
  `error.type` is `_OTHER` on activities and `Faulted` on the job.
- **No status.** Every other span has no status, which means that it did not fail. OpenTelemetry
  leaves the status OK to developers and operators, so a job that handled its faults has no status
  either.
- **Unfinished work.** If the job is aborted or unloaded, open activities get a span with the state
  `Executing` that ends with the last record. They count towards the [volume limits](volume-control.md)
  after the finished ones.
- **Work that never started.** An activity that the runtime planned and never ran has no span, such as
  the rest of a **Parallel** after a failure. If one of its inputs failed, it has a span with the status
  Error and `activity.started` set to `false`. An activity whose inputs ran before the job stopped has
  this field too.
- **Other workflows.** The trace covers the workflow instance that Super is attached to. A
  workflow that runs in its own instance needs its own Super Initialize, or a
  [trace context from its caller](trace-context.md#start-an-isolated-or-separate-workflow). In the same job
  it then adds a second job span to the same trace.
- **Queue items.** A container with [Link Trace From Item](trace-context.md#connect-queue-items) has a
  consumer span named after the queue. It is sent outside the limits of the volume policy.

The trace ID is the job key without hyphens, unless the job
[continues the trace of its caller](trace-context.md). Then the job span is below the caller's span.
The same guide shows how to pass the trace to HTTP services and other jobs and how to link queue items.
If the caller does not record its trace, Super sends no spans for the job.
Robot 2026.10 also sends [its own activity traces](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/tracing-and-data-controls)
to UiPath. Super neither reads nor changes them.

With M.Super.Diagnostics.Activities in the project, the job span also has the [run summary](run-summary.md). Its
[counts](telemetry/1.2.0.md#run-summary) include activities without a span.

### Suspended jobs

A long-running job can wait for hours and continue on another Robot. Each part sends its own job span for the
time that it ran. All of them have the trace ID and the parent of the first part.

| Attribute or field | Meaning |
| --- | --- |
| `run.segment` | Number of the part, starting at 1. Absent if the job was never suspended. |
| `run.suspended` | `true` if the part ended because the job was suspended |
| `run.outcome` | Only on the last part, because only that one knows how the workflow ended |
| Link | From each part to the job span of the part before it |

The names have the usual prefix `io.github.marius_bughiu.super.` An isolated or separate workflow in the same job has a
job span with its own outcome, so do not count these spans as jobs. The conventions say how to
[count jobs and their failures](telemetry/1.2.0.md#count-jobs). An activity that was open during the suspension appears in the first part with the state
`Executing`. The [span IDs](workflow-attachment.md#segments) are reproducible.

If an executor stops without an unload, the last saved state is loaded again. The part that stopped has sent
no job span then, and the link of the next one leads to a span that is missing.

## Choose activities

[Activity rules](activity-rules.md) and [capture levels](capture-level.md) can hide an activity. Its
children then appear below the next activity around it. The [volume policy](volume-control.md) makes one decision for all destinations.
By default a short successful job sends its root activity and the ten slowest others, without nested
sequences. A job with a fault or a duration of 30 seconds or more sends every eligible activity.
A failed activity is eligible even if it is a nested sequence. Spans that left before it failed
appear beside it instead of inside it. This can happen with `successPercent` 100 and in jobs of more
than a minute. An empty `exclude` avoids it.

A [Start Span](custom-spans.md) is sent even if the policy leaves out ordinary successful activities.

To send everything during a test, set **Project Settings → Super Extensions → Volume policy** to
`{"successPercent":100,"exclude":[]}`.

Every parent that a span names is in the trace. If a span leaves while an activity around it still
runs, that activity is sent later, whatever the policy decides about it. These spans and the job
span do not count toward the limits of the policy.

## Delivery and the end of a job

- Spans leave in the background, in batches of up to 512 or once a second. The queue holds 12,288
  spans. When it is full it drops new ones except the job span, so a parent can be missing. The
  [run summary](diagnostics.md) counts them.
- A collector can accept a request and reject some of its spans. Super warns once and counts the
  whole batch as failed. The same applies to an answer with the status 200 that is a web page.
- The exporter repeats a request after a lost connection or a status of 408, 429, 502, 503 or 504.
  It follows `Retry-After`. **Request timeout** covers one request with all repeats. Zero allows up
  to one hour. The request timeout in Outbound HTTP still ends a single attempt.
- At its end a workflow waits until all spans are sent, but never longer than **Flush timeout**. With
  a collector that is down, expect the full wait and a warning. The job keeps its own result. The
  waits of several sinks, such as Application Insights, add up.
- This wait repeats for each workflow instance that Super attaches to. If a job runs three of them
  one after the other, it can wait three times. A persisted job also waits each time it unloads. There the
  waits of several sinks overlap. Before a save without an unload the wait is
  [at most two seconds](workflow-attachment.md#delivery-before-a-save).
- Unsent spans are lost when the process ends. Nothing is stored on disk. For outages, run a
  collector near the Robots with a [persistent queue](https://opentelemetry.io/docs/collector/resiliency/).
- A request can arrive even if its answer does not. The repeat then duplicates its spans.
- The default policy releases activities at the end of a job, before a persistence point and when
  an activity ends more than 60 seconds after the previous release. No timer does this during a long
  wait. Set `successPercent` to 100 if spans must leave as soon as their activities end.

## Private data

By default a trace holds names of activities, their types, states and times, the workflow's file
name and the resource fields above. Activity names can contain business data. They pass through the
[redaction policy](redaction-policy.md) but no filter can recognize everything.

**Capture arguments** adds filtered argument values. It also makes them visible to other
extensions of the job. Read the [capture rules](telemetry-capture.md) first. **Capture exception
messages** adds the filtered message to failed spans and to exceptions that you record. Both are off by default. Super never
sends a stack trace. [Log messages](logs.md#private-data) are a third switch. With one of the first two on, a text that repeats a credential from Super's own
settings reads `Configuration details withheld.`, and an input that holds an exception is left out.
Header values with fewer than eight characters are not checked, because they would match other text. A longer value that is
also an ordinary name, such as a dataset, disappears from activity names too.

## Backends

A collector or a vendor's agent near the Robots is the better choice for production. It keeps the
backend's credentials off the Robots, can hold data during an outage and can sample whole traces.
The [backend guide](opentelemetry-backends.md) has a preset and a section for the OpenTelemetry Collector, Azure Monitor,
Datadog, Grafana Cloud, Honeycomb, New Relic, Dynatrace, Elastic, Splunk Observability, Sentry and Prometheus.
Super has not been tested with these backends.

## If no trace arrives

Messages with `SUPER-D021` are about settings and those with `SUPER-D009` about delivery.
Each one appears once for every workflow instance that runs Super Initialize.

| Robot log | What to do |
| --- | --- |
| `OpenTelemetry` is not in `sinks` | Install the package directly in the process. Check the allowed extensions and the variables that turn the exporter off. |
| `OpenTelemetry is dormant` | Correct the setting that the message names. |
| `OpenTelemetry sends no traces`, `no metrics` or `no logs` | The [preset](opentelemetry-backends.md) is for a backend without this signal. For traces and metrics it appears only if nothing else is on. Select another preset or **Generic OTLP**. |
| `could not be reached` or `did not answer in time` | Run [Check Super Connections](diagnostics.md#check-connectivity-on-demand). The status 405 is a good sign. The collector answered and refused only the test request. |
| `returned HTTP 401` or `403` | Check the header's name and value in the asset. With a preset, check that the key and the address belong to the same region or site. |
| `returned HTTP 404` | Check the path. `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` needs the complete URL, usually with `/v1/traces`. |
| `answered with a web page` | The address leads to another service or to a sign-in page. Check host, port and path. |
| `sent an invalid answer` | The server declared a protobuf answer, but the content was something else or incomplete. Check that the address belongs to an OTLP/HTTP endpoint. |
| `rejected some of its spans` or `log messages` | Look in the collector's own log. Super does not repeat the server's text. |
| `flush timed out` | The collector is down or slow. Compare **Flush timeout** with its response time. |

If a trace arrives but something in it is missing, check the following.

| Trace | What to do |
| --- | --- |
| It lacks activities | Compare `Volume` in [Get Super Status](diagnostics.md) with your rules. |
| Activities are below the job or below the wrong container | Select **Activity hierarchy** on the first Super Initialize. `SUPER-D010` in the Robot log names missing events. |
| A failed activity has no `exception` event and the `error.type` `_OTHER` | Select **Activity faults** in the same place. |
| An activity whose input failed is missing | Select **Activity faults**. Without it, such an activity appears only if nothing handled the failure. |

## Use it in a test host

A host that registers its own extensions creates and disposes the exporter itself. The same
variables and switches apply. One instance can serve several runs.

```csharp
using System.Activities;
using Super.Extensions;
using Super.OpenTelemetry.Activities;

using var traces = new OpenTelemetryExtension(settings: null);
new WorkflowInvoker(root).UseSuperExtensions(root, [traces]).Invoke();
```

## What is verified

The [tests](../tests/Super.OpenTelemetry.Activities.Tests) run workflows on .NET 8 and .NET 10 and
decode every request with Google's protobuf reader. The
[binding check](../tools/robot-checks/binding/README.md) loads the exporter on .NET 6, 8 and 10
beside the runtime's own diagnostics library.

A [Linux CI job](../tools/integration/README.md) is set up to send a job to an official OpenTelemetry
Collector and compare the trace that it received. It had not run when this page was written on
2026-12-23. Look at [its runs](https://github.com/marius-bughiu/super-activities/actions/workflows/ci.yml)
for the current result. Runs on a Robot, in Studio and against hosted backends are
[not verified yet](robot-compatibility.md#verify-opentelemetry-traces).

The package does not use the OpenTelemetry SDK. The [decision](opentelemetry-exporter.md) explains why.
