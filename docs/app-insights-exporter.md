# Decision on Application Insights delivery

**2026-12-22 · Implemented in source · Live validation and publication pending**

Use the Azure Monitor OpenTelemetry **log exporter** for custom events and its **trace exporter** for
[requests, dependencies and exceptions](app-insights-transactions.md). Call both directly for
[the classic SDK migration](https://github.com/marius-bughiu/super-activities/issues/103).
Microsoft [retires the classic .NET 2.x SDK on 2027-03-31](https://learn.microsoft.com/en-us/azure/azure-monitor/app/telemetry-channels).
Preserve the schema of the custom events and give each registered workflow extension its own sender.
A Robot operator can keep local authentication, use a managed identity or supply a service
principal secret through the [run configuration](configuration.md).
See the [migration guide](app-insights-connection.md).

## Alternatives

| Route | Legacy event behavior | Deployment and trade-offs |
| --- | --- | --- |
| Application Insights 3.2.0 | `TelemetryClient.TrackEvent` still emits events. In the loopback test it changed the caller's dictionary and added `CategoryName`. | Familiar API, with [breaking configuration and channel changes](https://github.com/microsoft/ApplicationInsights-dotnet/blob/main/BreakingChanges.md). It still brings Azure Monitor and OpenTelemetry into the executor. A successful `FlushAsync` accompanied a 403 and a 100 ms cancellation request did not bound a stalled send. |
| Azure Monitor exporter 1.10.0 | [Set `microsoft.custom_event.name` on a log](https://learn.microsoft.com/en-us/azure/azure-monitor/app/opentelemetry-add-modify#send-custom-events) and use an empty logger category. The loopback receiver saw EventData with the expected name and dimensions. | This is the chosen path. It exposes the credential, HTTP pipeline and retry storage directly. No collector, global logger or tracer is required. |
| OTLP exporter 1.22.0 to a customer Collector | [Native ingestion](https://learn.microsoft.com/en-us/azure/azure-monitor/containers/opentelemetry-protocol-ingestion) documents OTLP logs. We found no guarantee that a log attribute creates a `customEvents` row there. | No Azure SDK on the Robot. Operate a Collector, configure the data collection endpoint and rule and grant the Collector identity Monitoring Metrics Publisher on the rule. Direct Robot export was not verified. The Collector's [Azure Monitor exporter](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/main/exporter/azuremonitorexporter#custom-events) has its own custom event option on a separate route. |

The separate [OpenTelemetry trace exporter](opentelemetry.md) does not use the third route either.
It [encodes OTLP itself](opentelemetry-exporter.md).
The current implementation uses upstream libraries directly, with no dependency on another unpublished Super sink.
Do not install a second Application Insights SDK or the Azure Monitor distro for these events.

## HTTP transport

[AzureMonitorEventSink](../src/Super.AppInsights.Activities/AzureMonitorEventSink.cs)
passes a client from the [shared HTTP factory](outbound-http.md) to
`AzureMonitorExporterOptions.Transport` through
[`HttpClientTransport`](https://learn.microsoft.com/en-us/dotnet/api/azure.core.pipeline.httpclienttransport.-ctor).
Exporter 1.10.0 uses the [same REST client for offline replay](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/AzureMonitorTransmitter.cs#L89-L99).
The HTTP handler leaves redirects to the [exporter's destination checks](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/IngestionRedirectPolicy.cs#L70-L91).

**Check Super Connections** uses the initial [ingestion path](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Customizations/ApplicationInsightsRestClient.cs#L231-L239)
for a HEAD request. The SDK preserves a trailing slash on a non-root base path before
appending `/v2.1/track`. On upgrades, compare the probe URI with the actual POST in
[delivery tests](../tests/Super.AppInsights.Activities.Tests/DeliveryTests.cs). The
[probe result](app-insights-connection.md#configure-and-check-the-route) leaves token
acquisition and redirected destinations untested.

[Azure.Identity 1.21.0](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Identity_1.21.0/sdk/identity/Azure.Identity/CHANGELOG.md)
forwards credential types to Azure.Core, pinned here at 1.63.0.
The [service principal](https://github.com/Azure/azure-sdk-for-net/blob/117f784c4102d93b65978d3b3d72de36c8824105/sdk/core/Azure.Core/src/Identity/MsalConfidentialClient.cs#L90-L96)
and [managed identity](https://github.com/Azure/azure-sdk-for-net/blob/117f784c4102d93b65978d3b3d72de36c8824105/sdk/core/Azure.Core/src/Identity/MsalManagedIdentityClient.cs#L135-L142)
bearer flows accept a separate transport. Super keeps the ingestion certificate off
that client. MSAL can use its own client for token binding, a distinct feature from
mutual TLS at the collector.

The exporter's internal Statsbeat metrics use [separate exporter options](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/Statsbeat/AzureMonitorStatsbeat.cs#L268-L280)
and can query [VM metadata independently](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/Statsbeat/AzureMonitorStatsbeat.cs#L422-L432).
A second feature, the [customer SDK statistics](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/CustomerSdkStats/CustomerSdkStatsHelper.cs#L42-L53),
[repeats the metadata query](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/CustomerSdkStats/CustomerSdkStatsDimensions.cs#L73-L81) after the first
attempt to deliver events. An HTTP error does not trigger it while offline storage is off.

For deployments requiring all traffic to follow Super's settings, turn off both features
before executor startup. Set `APPLICATIONINSIGHTS_STATSBEAT_DISABLED=true` for the
[Statsbeat metrics](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/AzureMonitorTransmitter.cs#L225-L247)
and `APPLICATIONINSIGHTS_SDKSTATS_DISABLED=true` for the second query. These switches
affect the process. The [security page](security/M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds)
lists the destinations and what is sent.

## Requests, dependencies and exceptions

The [span tree](../src/Super.Extensions/SpanTree.cs) of Super.Extensions decides nesting, times, outcome and
selection. The [OpenTelemetry exporter](opentelemetry-exporter.md#how-the-parts-fit) sends the same spans with the
same IDs. [SpanActivity](../src/Super.AppInsights.Activities/SpanActivity.cs) copies a finished span to a
`System.Diagnostics.Activity`, the only type that the trace exporter reads. The exporter turns the kind `Server`
into a [request and `Internal` into an `InProc` dependency](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/TraceHelper.cs).
An event named `exception` becomes an exception.

- **No tracing of the host.** Super never starts these objects and registers no source, so no listener in the
  executor sees them.
- **Private members.** .NET has no public way to set a known span ID. Super sets `_spanId`, `_parentSpanId` and the
  setter of `Kind` by reflection, and probes them once. Without them it sends the legacy events and warns. On an
  upgrade of DiagnosticSource run [SpanActivityTests](../tests/Super.AppInsights.Activities.Tests/SpanActivityTests.cs) first.
- **Role.** An exporter reads role, instance and version from the provider that holds it. Each process that uses a
  sender therefore gets its own pair of providers. Only one pair is open per sender, and all share one transmitter.
- **Metric.** The trace exporter adds one `_OTELRESOURCE_` metric per batch, without an operation.

## Completion timestamps

The logging API normally timestamps the send call. A synchronous processor copies CoreWF's
completion time for automatic events or the original UTC submission time for explicit events into
[`LogRecord.Timestamp`](https://github.com/open-telemetry/opentelemetry-dotnet/blob/9db92a4e978b4ae432183c790259be48a475578f/src/OpenTelemetry/Logs/LogRecord.cs#L117-L121)
before batching. The timestamp travels with the typed log state, outside the user's properties.
The exporter writes it to the envelope's `time` field. The elapsed time travels separately as
the optional `DurationMs` custom dimension. The [export tests](../tests/Super.AppInsights.Activities.Tests/ActivityTimingExportTests.cs)
exercise the SDK's HTTP transport boundary. Rerun them on SDK upgrades because this relies on
the processor seeing the original state before OpenTelemetry copies its attributes.

## Binding experiment

Run the [reproducible comparison](../tools/robot-checks/binding/README.md) with .NET 6, 8 and 10
installed. On macOS arm64 with SDK 10.0.302, each cell below ran a UiPath.Workflow
`6.0.0-20240401-07` CodeActivity in a fresh process. The first run used the application's restored
graph. The second started an Activity using the host runtime's own DiagnosticSource, then loaded
the probe in the same default assembly load context. Each Azure probe constructed both
Azure.Identity 1.21.0 credential types, with Azure.Core 1.63.0, MSAL 4.90.0 and OpenTelemetry
1.18.0. These tests did not request tokens. The OTLP probe only initialized its exporter.

| Runtime | Standalone, all three routes | Preloaded, SDK 3 | Preloaded, Azure exporter | Preloaded, OTLP |
| --- | --- | --- | --- | --- |
| 6.0.36 | Loaded | Failed, requires 10 | Failed, requires 10 | Failed, requires 11 |
| 8.0.34 | Loaded | Failed, requires 10 | Failed, requires 10 | Failed, requires 11 |
| 10.0.10 | Loaded | Loaded | Loaded | Failed, requires 11 |

The failures were `FileLoadException` for `System.Diagnostics.DiagnosticSource` assembly version
`10.0.0.0` or `11.0.0.0`. Changing the package target to net8.0 alone would leave the conflict.
The host controls dependency resolution. Keep the existing net6.0 asset for evaluation.
.NET 6 is out of support and several dependencies warn that they do not support it.
Do not infer compatibility from successful restore or replace the Robot's assemblies.
The comparison also covers [M.Super.OpenTelemetry.Activities](opentelemetry-exporter.md#why-the-sdk-does-not-fit),
which has no such dependency. It loaded and delivered a trace in all six hosts.

In a separate test, a local pack of the new code was the only direct Super dependency in a
workflow host with a Robot API double. On **each** runtime six simultaneous CoreWF workflows
sent 24 events apiece to distinct local HTTP receivers. The receiver checked six completion
fields, Closed state, the configured event name and all 20 numbered checkpoints once. These
results are independent of Studio, production Robot executors and Azure.

## Delivery contract

- Read the job's configuration before creating an exporter. A disabled extension cannot
  send explicit events by falling through to standalone mode. For service principals,
  resolve the credential only after validating the destination, tenant and client.
  Keep standalone service principal senders within one workflow binding so equal client IDs
  cannot cause separate jobs to share a secret. Other standalone calls can reuse a matching
  sender in the same loaded package. Compare the resolved HTTP profiles before reuse,
  even on a standalone cache hit. Register the destination with the new workflow.
- Set the exporter sampling ratio to 1.0, clear its rate limit and disable trace-based log
  filtering. An unsampled caller stops requests, dependencies and exceptions before they reach the exporter.
  It must still allow [custom events](app-insights-transactions.md#callers).
- The [OpenTelemetry batch worker](https://github.com/open-telemetry/opentelemetry-dotnet/blob/core-1.18.0/src/OpenTelemetry/Internal/BatchExportThreadWorker.cs)
  can report a drained queue while the last POST is pending. Serialize export completion with
  flush on the background worker and inspect the HTTP status, including 206. One timed-out
  workflow need not wait for the SDK network timeout. Ingestion remains best effort.
- The [transmitter cache](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Monitor.OpenTelemetry.Exporter_1.10.0/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/TransmitterFactory.cs)
  keys on the literal connection alone. Reserve an ignored `SuperSender` field per active sender
  and reuse its value after disposal. Share only opaque slot IDs across plugin load contexts
  so reloading the same plugin can reuse the existing cache keys. Replace cached transport and credential pipelines
  with an empty, disposed sender. The SDK retains the cache key. Recheck isolation, memory
  release and field parsing on exporter upgrades.
- The [SDK store](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Monitor.OpenTelemetry.Exporter_1.10.0/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/AzureMonitorTransmitter.cs)
  can persist readable event data, including after a rejection. Require explicit permission
  through the storage setting. A simulated 503 left a file. A fresh sender with the same
  storage and a successful receiver replayed the event and removed the file. The default
  HTTP profile keeps the original location. Non-default profiles use separate partitions
  so a different proxy or client certificate cannot replay the backlog.

## Release checks

Complete these checks before publishing the migration. Record the results in
[#103](https://github.com/marius-bughiu/super-activities/issues/103) without secrets or raw payloads.

1. On each [licensed executor](robot-compatibility.md#verify-execution-on-a-licensed-test-robot)
   record the actual loaded DiagnosticSource, workflow, Azure.Core and identity assembly versions
   and any load errors. Exercise both cold start and an already instrumented process. Resolve
   conflicts or explicitly narrow support before release.
2. Use a disposable test resource and synthetic workflow. Compare the [README query](../README.md#queries-on-legacy-events)
   for 1.0.1 and the new package with **Legacy events** on, grouping each run by its own workflow ID. Check the same
   activity names, states, counts and explicit Track Event dimensions. Then run the
   [transaction checks](robot-compatibility.md#verify-application-insights-transactions).
3. With local authentication disabled, confirm rows from both a managed identity and a service
   principal. Test a service principal with a job environment secret and again with a credential
   supplied by the workflow. Verify the source in Verbose logs and check that no values appear.
   Check one warning for a rejected connection-string batch and no rows for it.
   Repeat the outage and recovery check on a persistent test profile. Remove the test backlog.
4. Inspect the packed dependency graph and test a clean upgrade using matched packages.
   Publish Abstractions, Core, the new major Extensions release and App Insights in that order. Verify the
   NuGet versions and dependencies against the [release plan](../CLAUDE.md#release-trains).
   Target completion before 2027-03-31.
