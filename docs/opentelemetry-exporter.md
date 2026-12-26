# Decision on OTLP delivery

**2026-12-23 · Implemented in source · Live Robot validation pending**

Encode OTLP in **M.Super.OpenTelemetry.Activities** and send it with the runtime's own HTTP client.
Do not reference the OpenTelemetry SDK or one of its exporters. This decision covers the
[trace exporter](opentelemetry.md) and the [metrics](metrics.md) and [log messages](logs.md) of the same package, which use
the same parts.

## Why the SDK does not fit

An extension runs inside the Robot's executor. The executor can already have loaded the runtime's own
`System.Diagnostics.DiagnosticSource`. A package that needs a newer version then fails to load. The
[binding comparison](../tools/robot-checks/binding/README.md) reproduces this in a workflow host.
These results are from macOS arm64 with SDK 10.0.302.

| Runtime of the host | OTLP exporter 1.22.0 | This package |
| --- | --- | --- |
| 6.0.36 | Failed, requires DiagnosticSource 11 | Loaded and delivered a trace |
| 8.0.34 | Failed, requires DiagnosticSource 11 | Loaded and delivered a trace |
| 10.0.10 | Failed, requires DiagnosticSource 11 | Loaded and delivered a trace |

The host decides which versions are loaded. A package cannot repair this for itself.

## Alternatives

| Route | Why not |
| --- | --- |
| OpenTelemetry SDK and OTLP exporter 1.22.0 | Fails to load on every supported runtime once the host has loaded its own copy. |
| OpenTelemetry 1.9.0, the last release with a .NET 6 build | Its [API package](https://www.nuget.org/packages/OpenTelemetry.Api/1.9.0) needs DiagnosticSource 8, which is newer than the copy of a .NET 6 host. Its [exporter](https://www.nuget.org/packages/OpenTelemetry.Exporter.OpenTelemetryProtocol/1.9.0) adds Google.Protobuf and gRPC libraries to the executor. |
| `ActivitySource` from the runtime with a listener of our own | Sources and listeners belong to the whole process. Robot 2026.10 [traces activities](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/tracing-and-data-controls) itself, and another listener could export the same activity again. The span tree does not need them. |
| gRPC | Needs a gRPC library or an HTTP/2 framing of our own. The [specification](https://github.com/open-telemetry/opentelemetry-specification/blob/v1.64.0/specification/protocol/exporter.md#specify-protocol) asks for only one of gRPC and HTTP with protobuf, and prefers the latter. |
| HTTP with JSON | Needs a second encoder, because [OTLP has its own JSON rules](https://github.com/open-telemetry/opentelemetry-proto/blob/v1.12.0/docs/specification.md#json-protobuf-encoding) for IDs, enumerations and 64-bit numbers. A collector accepts both forms, and [Dynatrace](https://docs.dynatrace.com/latest/ingest/opentelemetry/otlp-api) requires the binary one. |

The cost is about 200 lines of encoding that this repository maintains. OTLP is
[stable](https://github.com/open-telemetry/opentelemetry-proto/blob/v1.12.0/README.md#stability-definition),
so existing field numbers do not change.

## How the parts fit

- [SpanTree](../src/Super.Extensions/SpanTree.cs) in Extensions turns tracking records into finished
  spans. It decides nesting, times, status and selection. It knows nothing about OTLP, so
  [Application Insights requests and dependencies](app-insights-transactions.md)
  use the same spans with the same IDs. The trace ID comes from
  [RunContext](run-context.md#trace-identity-and-lifetime) when the first span leaves. A host that
  registers the exporter itself can send spans before Super Initialize knows the job. The whole trace
  then keeps the preliminary ID.
- [ProtoWriter](../src/Super.OpenTelemetry.Activities/ProtoWriter.cs) writes the protobuf format.
  [OtlpRequest](../src/Super.OpenTelemetry.Activities/OtlpRequest.cs) writes the resource, the scope and
  attributes and splits requests by size. Logs and metrics have the same envelope.
  [SpanEncoder](../src/Super.OpenTelemetry.Activities/SpanEncoder.cs) is the only part for traces, [MetricEncoder](../src/Super.OpenTelemetry.Activities/MetricEncoder.cs) for metrics and [LogEncoder](../src/Super.OpenTelemetry.Activities/LogEncoder.cs) for log messages.
- [MetricStore](../src/Super.OpenTelemetry.Activities/MetricStore.cs) adds up the values of a run. Which run a value
  belongs to in a backend is a [decision of its own](metrics-identity.md).
- [OtlpTarget](../src/Super.OpenTelemetry.Activities/OtlpTarget.cs) decides for each signal whether a run sends it, to which
  address and with which headers. Every new exporter must ask it first. It reads the [presets](opentelemetry-backends.md) from
  [one data file](../src/Super.OpenTelemetry.Activities/Resources/Presets.json).
- [OtlpClient](../src/Super.OpenTelemetry.Activities/OtlpClient.cs) sends a request and applies the
  rules below. The [sink pipeline](sink-delivery.md) owns the queue and the wait at the end of a job.
  Its own retries are off.

## Delivery rules

These rules follow [OTLP 1.12.0](https://github.com/open-telemetry/opentelemetry-proto/blob/v1.12.0/docs/specification.md#otlphttp)
and the [exporter specification 1.64.0](https://github.com/open-telemetry/opentelemetry-specification/blob/v1.64.0/specification/protocol/exporter.md).
Check both when you change the client.

- Every status from 200 to 299 is a success, even without a body. Datadog, for example, answers 202.
- Repeat a request after 408, 429, 502, 503, 504 or a lost connection. Wait as long as `Retry-After`
  says. Without it, wait about one second and up to five seconds later, with a random part. Give up
  at once if the wait would pass the timeout.
- One timeout covers all attempts and waits of a request.
- Never repeat a request after a partial success. Count the rejected records.
- Read at most 4 MiB of an answer. Never log text from the server, the address or a header.
- Keep a request below 900,000 bytes before compression. New Relic documents the smallest limit, one
  million bytes.

The exporter differs from the specification in these points:

| Specification | Here |
| --- | --- |
| Without an address, send to `http://localhost:4318` | Stay dormant. Most Robots have no local collector, and each job would wait for it. |
| Attributes set by the application [rank above](https://github.com/open-telemetry/opentelemetry-specification/blob/v1.64.0/specification/resource/sdk.md#specifying-resource-information-via-an-environment-variable) `OTEL_RESOURCE_ATTRIBUTES` | Variables win over project settings, so an operator can correct a published process. |
| Read certificates from `OTEL_EXPORTER_OTLP_CERTIFICATE` and the two client variables | Warn and use the [Outbound HTTP](outbound-http.md) profile, which all sinks share. |

Exports must not create telemetry of their own. The shared HTTP client therefore sends no trace
headers and creates no HTTP client span, even if another library in the executor listens for them.
The experimental connection spans of .NET 9 and later are separate and not covered.

## Tests

[OtlpMessage](../tests/Super.OpenTelemetry.Activities.Tests/OtlpMessage.cs) reads requests with
Google's protobuf reader and a table of the official field numbers. It shares nothing with the encoder.
For a new field, copy its number and type from the
[definitions](https://github.com/open-telemetry/opentelemetry-proto/tree/v1.12.0/opentelemetry/proto) into the
table first. The [collector job](../tools/integration/README.md) in CI is meant as a second check that does
not depend on this table. It had not run when this decision was recorded.
