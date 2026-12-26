# Send traces to a hosted backend

A preset knows how a backend takes [OTLP](opentelemetry.md): the path of each signal, the header for the key and the signals that
it accepts. You enter the address and the key.

1. Install the package and Super Initialize as in the [exporter guide](opentelemetry.md#send-a-first-trace).
2. Select the backend in **Project Settings → OpenTelemetry → Preset**.
3. Enter the OTLP address that the backend shows for your account in **Endpoint**. With every preset
   except [Generic OTLP](#generic-otlp) you can also enter the complete address of one signal, such as one that ends in
   `/v1/traces`.
4. Store the key alone, without a header name or a scheme, in a credential asset. Then
   [supply it to the job](#supply-the-key).
5. Run the process and look for `OpenTelemetry` in `sinks` on the Robot's startup line.

Super sends traces today. The guide also lists metrics and logs, which are
[planned](https://github.com/marius-bughiu/super-activities/issues/14)
[later](https://github.com/marius-bughiu/super-activities/issues/138). If a backend does not accept a signal, Super does not send it.

**Prefer a Collector or the agent of the vendor for production.** Direct export suits development and a few Robots. Super
stores nothing on disk, so an outage of the backend loses data.

## Supply the key

With **Robot 25.10 or later**, enter the variables in the **Environment Configuration** of the process in Orchestrator.
`OtlpKey` is a secret asset in the same folder.

```text
SUPER_OPENTELEMETRY_PRESET=GrafanaCloud
SUPER_OPENTELEMETRY_ENDPOINT=https://otlp-gateway-prod-eu-west-2.grafana.net/otlp
SUPER_OPENTELEMETRY_API_KEY=%ASSETS/OtlpKey%
```

With an older Robot, set **API key asset** in the project settings to `asset:OtlpKey` and
[pass the asset's value](configuration.md#supply-assets-from-the-workflow) to Super Initialize in **Credentials** under the
name `OtlpKey`. Super ignores a key that is written into the project settings. A key never appears in a log message. With
a preset that needs a key, the exporter stays dormant until it has one. The other presets do not need the asset, so it
can be missing.

The key goes to the address in effect. If a variable changes the address, the new server receives the key.

## Which value wins

| Rank | Source | Address | Headers |
| --- | --- | --- | --- |
| 1 | Super's variables | `SUPER_OPENTELEMETRY_ENDPOINT` | `SUPER_OPENTELEMETRY_HEADERS` |
| 2 | Standard variables | `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, then `OTEL_EXPORTER_OTLP_ENDPOINT` | `OTEL_EXPORTER_OTLP_TRACES_HEADERS`, then `OTEL_EXPORTER_OTLP_HEADERS` |
| 3 | Project settings | **Endpoint** | **Headers asset** |
| 4 | Preset | Only the preset OpenTelemetry Collector has one | The header for the key and fixed headers |

- A header that you enter wins over a header of the same name from the preset. Your other headers are added.
- The path of the preset applies to `SUPER_OPENTELEMETRY_ENDPOINT` and **Endpoint**. The OpenTelemetry specification fixes the
  path of the standard variables. `OTEL_EXPORTER_OTLP_ENDPOINT` always gets `v1/traces`, and
  `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` stays as it is.
- A variable changes the address but not the signals that the preset accepts. Select **Generic OTLP** to send a signal that the
  preset leaves out.
- A name that is not in the list keeps the exporter dormant. Spaces and capital letters do not matter.

Super's requests have up to 900,000 bytes before compression, which is below every limit in this guide. A single span above this
size gets a request of its own.

## Backends

The values come from the documentation of each vendor on 2026-12-24. Super has not been tested with these backends. Vendors change
their addresses and limits, so follow the sources if something does not match.

### Generic OTLP

| | |
| --- | --- |
| Endpoint | Required, such as `https://collector.example.org:4318` |
| API key asset | Not used |
| Traces | `v1/traces` |
| Metrics | `v1/metrics` |
| Logs | `v1/logs` |

This is the default. Nothing changes for a project without a preset. Enter the address and the
headers yourself, as in the [exporter guide](opentelemetry.md#supply-an-api-key). Use it for every backend that has
no preset.

**Endpoint** must be the base address here, because Super always adds `/v1/traces` to it. If the backend shows a complete
address for traces, remove `/v1/traces` from its end. If it ends in another path, set the variable
`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` to the complete address and leave `SUPER_OPENTELEMETRY_ENDPOINT` unset.

Sources: [1](https://opentelemetry.io/docs/specs/otel/protocol/exporter/).

### OpenTelemetry Collector

| | |
| --- | --- |
| Endpoint | `http://localhost:4318` unless you set another |
| API key asset | Not used |
| Traces | `v1/traces` |
| Metrics | `v1/metrics` |
| Logs | `v1/logs` |

Use a Collector near the Robots for production. It keeps the key of the backend off the Robots, stores data during
an outage and can send it to several backends. It can also translate for a backend that takes only gRPC, which Super
does not support.

The preset sends to a Collector on the same computer. Set **Endpoint** if it runs elsewhere. If your Collector asks
for a credential, use **Headers asset**.

Sources: [1](https://opentelemetry.io/docs/specs/otel/protocol/exporter/), [2](https://opentelemetry.io/docs/collector/configuration/).

### Azure Monitor

| | |
| --- | --- |
| Endpoint | Required, such as `https://collector.example.org:4318` |
| API key asset | Not used |
| Traces | `v1/traces` |
| Metrics | `v1/metrics`, delta temporality |
| Logs | `v1/logs` |

**You need your own Collector.** Azure Monitor takes OTLP through a Collector, through the Azure Monitor Agent on Azure
and Azure Arc machines or through the add-on for Azure Kubernetes Service. Its cloud address needs a Microsoft Entra
token, which expires. Microsoft does not describe how to send to it from an application without a Collector, and
this package cannot sign in there.

1. Follow Microsoft's guide to set up a Collector with the Azure Authentication extension. The identity of the
   Collector needs the role **Monitoring Metrics Publisher** on the data collection rule.
2. Enter the address of the Collector in **Endpoint**.

Without an address, or with an address that ends in `.ingest.monitor.azure.com`, the exporter stays dormant and the
Robot log says why. To send without a Collector, use [M.Super.AppInsights.Activities](app-insights-transactions.md).

Sources: [1](https://learn.microsoft.com/en-us/azure/azure-monitor/containers/opentelemetry-protocol-ingestion), [2](https://learn.microsoft.com/en-us/azure/azure-monitor/containers/opentelemetry-options).

### Datadog

| | |
| --- | --- |
| Endpoint | Required, such as `https://otlp.datadoghq.com` |
| API key asset | Required, sent as `dd-api-key: {key}` |
| Traces | `v1/traces` with `compute_stats: true`, up to 15,728,640 bytes |
| Metrics | `v1/metrics`, delta temporality, up to 5,347,737 bytes |
| Logs | `v1/logs`, up to 5,347,737 bytes |

Take the address from Datadog's page after you select your site there. The key is an API key of the organization. A
403 usually means that the address belongs to another site. The header `compute_stats` makes Datadog calculate
trace metrics. To turn that off, add `compute_stats=false` to the headers.

Datadog recommends its Agent or a Collector for production. It offers the direct address for places where neither
can run. With an Agent, use the preset OpenTelemetry Collector and the
[OTLP port of the Agent](https://docs.datadoghq.com/opentelemetry/otlp_ingest_in_the_agent/).

**Unverified:** The example address is documented for metrics on the US1 site. Datadog's page fills in the address for traces and logs from the site that you select.

Sources: [1](https://docs.datadoghq.com/opentelemetry/setup/otlp_ingest/), [2](https://docs.datadoghq.com/opentelemetry/setup/otlp_ingest/traces/), [3](https://docs.datadoghq.com/opentelemetry/setup/otlp_ingest/metrics/), [4](https://docs.datadoghq.com/opentelemetry/setup/otlp_ingest/logs/).

### Grafana Cloud

| | |
| --- | --- |
| Endpoint | Required, such as `https://otlp-gateway-prod-eu-west-2.grafana.net/otlp` |
| API key asset | Required, sent as `Authorization: Basic {key}` in Base64 |
| Traces | `v1/traces` |
| Metrics | `v1/metrics`, cumulative temporality |
| Logs | `v1/logs`, up to 64,000,000 bytes |

Open the **OpenTelemetry** tile of your stack. It shows the address and the instance ID and creates a token. The asset holds
the instance ID, a colon and the token, such as `123456:glc_...`. Super encodes the pair. The encoded text that Grafana
shows after `Basic` works too.

A trace can have 5 MB, and an attribute value of a span 2,048 bytes. Grafana recommends Grafana Alloy, its own
Collector, for production and direct export for development and tests.

**Unverified:** The temporality comes from an article about Grafana Mimir. The documentation of the OTLP address does not name one.

Sources: [1](https://grafana.com/docs/grafana-cloud/send-data/otlp/send-data-otlp/), [2](https://grafana.com/docs/grafana-cloud/send-data/otlp/otlp-format-considerations/), [3](https://grafana.com/docs/opentelemetry/collector/opentelemetry-collector/), [4](https://grafana.com/blog/opentelemetry-metrics-a-guide-to-delta-vs-cumulative-temporality-trade-offs/).

### Honeycomb

| | |
| --- | --- |
| Endpoint | Required, such as `https://api.honeycomb.io` |
| API key asset | Required, sent as `x-honeycomb-team: {key}` |
| Traces | `v1/traces`, up to 15,000,000 bytes |
| Metrics | `v1/metrics`, up to 15,000,000 bytes |
| Logs | `v1/logs`, up to 15,000,000 bytes |

The address for the EU is `https://api.eu1.honeycomb.io`. The key is a Honeycomb API key. Honeycomb
Classic also needs a dataset, so add `x-honeycomb-dataset=...` to the headers. Use a Collector to sample or to
keep data during an outage.

Sources: [1](https://docs.honeycomb.io/send-data/opentelemetry/), [2](https://docs.honeycomb.io/send-data/opentelemetry/collector/), [3](https://docs.honeycomb.io/send-data/metrics/).

### New Relic

| | |
| --- | --- |
| Endpoint | Required, such as `https://otlp.nr-data.net` |
| API key asset | Required, sent as `api-key: {key}` |
| Traces | `v1/traces`, up to 1,000,000 bytes |
| Metrics | `v1/metrics`, delta temporality, up to 1,000,000 bytes |
| Logs | `v1/logs`, up to 1,000,000 bytes |

The example is the address for the US. Use `https://otlp.eu01.nr-data.net` for the EU, `https://otlp.jp.nr-data.net`
for Japan and `https://gov-otlp.nr-data.net` for FedRAMP. The key is a license key.

New Relic cuts attribute values at 4,095 characters. It checks the data after it has accepted a request, so look for
integration errors there if spans are missing. Use a Collector to sample or to keep data during an outage.

Sources: [1](https://docs.newrelic.com/docs/opentelemetry/best-practices/opentelemetry-otlp/), [2](https://docs.newrelic.com/docs/opentelemetry/best-practices/opentelemetry-best-practices-logs/).

### Dynatrace

| | |
| --- | --- |
| Endpoint | Required, such as `https://abc12345.live.dynatrace.com/api/v2/otlp` |
| API key asset | Required, sent as `Authorization: Bearer {key}` |
| Traces | `v1/traces`, up to 8,000,000 bytes |
| Metrics | `v1/metrics`, delta temporality, up to 4,000,000 bytes |
| Logs | `v1/logs` |

Replace `abc12345` with the ID of your environment. The address of an ActiveGate looks like
`https://<activegate>:9999/e/<environment>/api/v2/otlp`. The key is a platform token with the scopes
`openpipeline:traces:ingest`, `openpipeline:metrics:ingest` and `openpipeline:logs:ingest`. A classic access token has
another scheme. Send it in **Headers asset** as `Authorization=Api-Token%20...`, which also replaces the key.

Dynatrace refuses spans that ended more than 60 minutes ago. For jobs with long waits set `successPercent` in the
[volume policy](volume-control.md) to 100, so that spans leave as soon as their activities end. The limits for requests are those of an ActiveGate for
traces and of the API for metrics. A Collector is needed only for gRPC, for sampling or to keep data during an outage.

Sources: [1](https://docs.dynatrace.com/docs/ingest-from/opentelemetry/otlp-api), [2](https://docs.dynatrace.com/docs/ingest-from/opentelemetry/otlp-api/ingest-traces), [3](https://docs.dynatrace.com/docs/ingest-from/opentelemetry/otlp-api/ingest-otlp-metrics), [4](https://docs.dynatrace.com/docs/ingest-from/opentelemetry/otlp-api/ingest-logs).

### Elastic

| | |
| --- | --- |
| Endpoint | Required, such as `https://my-project.ingest.example.org` |
| API key asset | Required, sent as `Authorization: ApiKey {key}` |
| Traces | `v1/traces`, up to 4,000,000 bytes |
| Metrics | `v1/metrics`, delta temporality, up to 4,000,000 bytes |
| Logs | `v1/logs`, up to 4,000,000 bytes |

Copy the **Direct endpoint** of the managed OTLP endpoint from the Elastic Cloud console. It has a host of its own and is
not the address of Elasticsearch. The key is an API key as the console shows it.

The managed endpoint exists only in Elastic Cloud. For a cluster of your own, run an Elastic Agent as a gateway and use the
preset OpenTelemetry Collector. The sizes are the batch limits that Elastic recommends. On Elastic Cloud
Hosted with a Stack before 9.5.3, delta counters are stored as gauges.

**Unverified:** The page names OTLP and shows the standard variables of an SDK, but does not say that HTTP with protobuf is accepted.

Sources: [1](https://www.elastic.co/docs/reference/managed-inputs/managed-otlp-endpoint), [2](https://www.elastic.co/docs/reference/opentelemetry/compatibility/limitations).

### Splunk Observability

| | |
| --- | --- |
| Endpoint | Required, such as `https://ingest.us0.observability.splunkcloud.com` |
| API key asset | Required, sent as `X-SF-Token: {key}` |
| Traces | `v2/trace/otlp` |
| Metrics | `v2/datapoint/otlp`, delta temporality |
| Logs | Not accepted |

Replace `us0` with your realm. The key is an access token that may ingest data. This preset is for Splunk Observability
Cloud and not for an HTTP Event Collector of the Splunk platform. Send logs through a Collector.

The paths differ from the standard. If you use `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, enter the complete URL with
`/v2/trace/otlp`. `OTEL_EXPORTER_OTLP_ENDPOINT` does not work here, because its path is fixed.

Sources: [1](https://dev.splunk.com/observability/reference/api/ingest_data/latest), [2](https://help.splunk.com/en/splunk-observability-cloud/manage-data/splunk-distribution-of-the-opentelemetry-collector/get-started-with-the-splunk-distribution-of-the-opentelemetry-collector/collector-components/exporters/otlphttp-exporter), [3](https://help.splunk.com/en/splunk-observability-cloud/manage-data/metrics-metadata-and-events/metrics-events-and-metadata/get-started-with-metrics).

### Sentry

| | |
| --- | --- |
| Endpoint | Required, such as `https://o1.ingest.sentry.io/api/2/integration/otlp` |
| API key asset | Required, sent as `x-sentry-auth: sentry sentry_key={key}` |
| Traces | `v1/traces` |
| Metrics | Not accepted |
| Logs | `v1/logs` |

Open **Project settings → Client Keys (DSN)**. It shows the address and the public key. The asset holds the public key
alone.

Sentry does not accept OTLP metrics. It drops span events, so the `exception` event of a failed activity and the events
of [Add Span Event](custom-spans.md) are missing there. The status and `error.type` of the span stay. Links between
spans are visible but cannot be searched. Use a Collector to send metrics elsewhere or to serve several projects.

Sources: [1](https://docs.sentry.io/concepts/otlp/), [2](https://docs.sentry.io/concepts/otlp/direct/traces/), [3](https://docs.sentry.io/concepts/otlp/direct/logs/).

### Prometheus

| | |
| --- | --- |
| Endpoint | Required, such as `https://prometheus.example.org/api/v1/otlp` |
| API key asset | Not used |
| Traces | Not accepted |
| Metrics | `v1/metrics`, cumulative temporality |
| Logs | Not accepted |

**Prometheus takes metrics only, and Super does not send metrics [yet](https://github.com/marius-bughiu/super-activities/issues/14).**
With this preset the exporter stays dormant and says so once in the Robot log.

Start Prometheus with `--web.enable-otlp-receiver`. The receiver is off by default because Prometheus works without a
sign-in, so put it behind a proxy that asks for one and supply the credential in **Headers asset**. Delta metrics need
an experimental feature flag. To store traces too, use a Collector that divides the signals.

Sources: [1](https://prometheus.io/docs/guides/opentelemetry/).

## Keep the presets current

Maintainers review [Presets.json](../src/Super.OpenTelemetry.Activities/Resources/Presets.json) before each release of the package
and at least every six months. Compare each preset with its sources, correct this guide and set `reviewed` to the date of the
review. A test compares this guide with the file. It does not check the age of the review. A size, a temporality or a path that is
missing in the file is not documented by the vendor or is the standard one.

You cannot add a preset of your own, so the file has no published schema. **Generic OTLP** with
`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` and headers reaches any address with any header. To suggest a backend,
[open an issue](https://github.com/marius-bughiu/super-activities/issues).

## What is verified

The [tests](../tests/Super.OpenTelemetry.Activities.Tests/PresetTests.cs) send a job with each preset to a local receiver and check
the path, the headers and that the key is in no log message, setting or span. Checks with real accounts are
[still open](robot-compatibility.md#verify-opentelemetry-traces).
