# Connect a Robot to Application Insights

This page covers destinations, identities, delivery and **Track Event**. See
[a job as one transaction](app-insights-transactions.md) for the telemetry itself.

Open the Application Insights resource in the Azure portal and copy **Connection string**
from **Overview**. Supply it to the job as `SUPER_APPINSIGHTS_CONNECTION_STRING`.
Super also reads `APPLICATIONINSIGHTS_CONNECTION_STRING` when the Super variable is absent.
Use separate resources if test data must stay out of production.
Keep argument capture off until you have reviewed the [capture rules](telemetry-capture.md).

## Choose the destination per deployment

The [configuration resolver](configuration.md) supplies settings for automatic telemetry and
standalone **Track Event** calls. Environment values take precedence over workflow inputs,
the machine file and project defaults. The Robot log identifies each source without
printing the setting's value. Check the log at Verbose level when a deployment uses an
unexpected resource.

- You can leave **Project Settings → App Insights → Connection string** blank and supply
  the value at deployment. The existing Studio setting remains available as a routing
  default for Debug and Runtime. It cannot authenticate an Entra-protected destination.
- To use an asset, enter a reference such as `asset:Monitoring`. Supply the retrieved
  text under `Monitoring` in the **Configuration** input of **Super Initialize**, or use
  a host that provides the asset. Run the initializer first when using workflow inputs.
  An unavailable asset follows the [attach failure policy](configuration.md).
- To disable all Super monitoring, set `SUPER_DISABLED=true`. To stop only this extension,
  add `Super.AppInsights.Activities.AppInsightsActivityExtension` to
  `SUPER_DISABLED_EXTENSIONS`. Both switches apply even without an initializer.
- `OTEL_SDK_DISABLED=true` in the environment of the Robot process [turns this extension off](app-insights-transactions.md#limits)
  too, because it uses the OpenTelemetry SDK.

## What changed since 1.0.1

The field has a new label and validation. The saved key is still `Super.AppInsights.InstrumentationKey`.
Self-hosted clients can assign the full string to `AppInsightsSettings.InstrumentationKey`.
The source revision replaces the classic SDK. Upgrade App Insights and Extensions together.
Rebuild custom hosts. Remove the `TelemetryConfiguration` argument to use the built-in exporter,
or pass an [IAppInsightsEventSink](../src/Super.AppInsights.Activities/IAppInsightsEventSink.cs)
to `AppInsights.Create` or `CreateFromProjectSettings`. A supplied sink takes precedence over
connection, credential and storage settings. The caller owns its lifetime and network
configuration. Super cannot infer a connectivity check address for a supplied sink.
Use one sink per extension. Both `TrackEvent` and `Flush` now run serially on a worker.
After a manual `TrackCustomEvent`, call `Flush` before inspecting the destination.
Dispose the extension before releasing the caller-owned sink. After a timeout, wait for
`extension.DeliveryCompletion` outside the workflow before releasing that sink. Its calls
can continue while queued work drains.
The [package upgrade instructions](../README.md#how-super-finds-extensions) cover the separate
change to extension registration.

Each job is now [a request with dependencies and exceptions](app-insights-transactions.md). The custom event
per activity is off unless you turn on [Legacy events](#legacy-events).

Automatic telemetry now follows the [volume policy](volume-control.md). On short successful
runs the default selection keeps the root and up to ten of the slowest other activities.
For immediate submission including nested sequences, set `Super.Extensions.VolumePolicy`
to `{"successPercent":100,"exclude":[]}`. Activity rules and rate limits still apply.

Studio and Super Initialize validate the [connection string format](https://learn.microsoft.com/en-us/azure/azure-monitor/app/connection-strings).
Super trims surrounding whitespace and one matching pair of single or double quotes. The limit
is 4,096 characters after trimming. Use unique, semicolon-separated `name=value` fields with a
hyphenated GUID for `InstrumentationKey`. A final semicolon is fine. Keep portal fields such as
`ApplicationId`. Endpoint overrides must be absolute HTTP or HTTPS base URLs without embedded
credentials, query strings or fragments. Use HTTPS in production. For a reverse proxy,
set the base path without a final slash. The [pinned exporter](app-insights-exporter.md#http-transport)
sends to `/monitor/v2.1/track` for `/monitor` and `/monitor//v2.1/track` for `/monitor/`.
A host with no base path uses `/v2.1/track` with or without a final slash.
The exporter also needs 45 characters for a per-sender identifier after removing portal
metadata. A very long ingestion URL can exceed this budget and leave the sender dormant.

| What the Robot sees | What to do |
| --- | --- |
| Empty setting | Super Initialize or the first Track Event warns once per workflow. Set the value for the current execution mode. |
| Invalid setting | The extension stays registered and sends nothing. Check the single error at initialization. It identifies the problem without echoing the setting. |
| Bare GUID or a string without `IngestionEndpoint` and `EndpointSuffix` | The SDK uses global ingestion. Super warns once per activation. Copy the full string from Overview because a key alone cannot determine the region. |
| Explicit `IngestionEndpoint` or a valid `EndpointSuffix` | The SDK uses the configured endpoint or constructs one from the suffix. An explicit ingestion endpoint takes precedence. |

A dormant or disabled App Insights client does not request automatic argument capture.
Other extensions can still request capture independently.

## Regional and sovereign clouds

This example shows the syntax with a placeholder key. Copy your own resource's entire value.

```text
InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://southcentralus.in.applicationinsights.azure.com/
```

Allow outbound HTTPS from the Robot to the resource's ingestion host, usually TCP 443.
For a custom proxy use its configured host and port. Check the
[Azure Monitor firewall reference](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/azure-monitor-network-access#application-insights-ingestion)
for current destinations. Global endpoints are deprecated.

| Setting | Example destination |
| --- | --- |
| Regional `IngestionEndpoint` | The exact host in the string, such as `southcentralus.in.applicationinsights.azure.com` |
| `EndpointSuffix=applicationinsights.us` | `dc.applicationinsights.us` for Azure Government |
| `EndpointSuffix=applicationinsights.azure.cn` | `dc.applicationinsights.azure.cn` for Azure China |
| Legacy fallback with the current SDK | `dc.services.visualstudio.com` |

The suffix is a DNS name. Omit the scheme, port and path. If the string includes a location
with the suffix, the SDK prefixes that location to the generated host. Use the endpoints
assigned to the resource in its own cloud.

## Configure and check the route

Set **Project Settings → Super Extensions → Outbound HTTP** or supply
`Super.Extensions.OutboundHttp` through the [configuration resolver](configuration.md).
The built-in exporter uses the [shared HTTP settings](outbound-http.md) for automatic
events, Track Event and offline retries. The defaults use .NET's system proxy and system trust.
For a forward proxy, keep the resource's ingestion endpoint and configure the proxy in
Outbound HTTP. Supply the proxy password separately. An invalid profile leaves the sender
dormant. A host-created sender uses the profile resolved at construction.

Run **Check Super Connections** after **Super Initialize**, or after the first standalone
**Track Event** has created a sender. It checks each registered HTTP destination. For
`AppInsights` it sends a `HEAD` to the configured ingestion route through the same proxy
and TLS settings, including any client certificate. It sends no event body or Entra
token and does not follow redirects.

Find `AppInsights` in the activity's `Status.Sinks` output. Its `Connectivity` is null
until checked. **Get Super Status** reads the last result without sending another request.

| Result | What to check |
| --- | --- |
| `CheckedAt` | UTC completion time. Run the check again after a network change. |
| `Stage` | For `Dns`, check name resolution. For `Proxy`, check the route and proxy credentials. For `Tls`, check host name, trust, certificate dates and any client certificate. |
| `Reachable` and `StatusCode` | A 405 at `Http` means the server replied but refused HEAD. A 407 indicates a proxy challenge. A status may be absent if the connection failed. |

Verify a test event in Application Insights Logs separately. A reachable endpoint can
still reject a POST or the Robot's identity.

## Resources with local authentication disabled

An instrumentation key identifies the destination. It cannot authenticate the Robot to
[Microsoft Entra protected ingestion](https://learn.microsoft.com/en-us/azure/azure-monitor/app/azure-ad-authentication).
Keep the connection string in **every** mode. Assign **Monitoring Metrics Publisher** to the
identity at the Application Insights resource scope. Configure **Authentication** in both
Studio modes, using a distinct identity and destination for testing where possible.

| Authentication | When to use it | Robot configuration |
| --- | --- | --- |
| `ConnectionString` (default) | Local authentication is permitted | No identity. An Entra-only resource rejects these events. |
| `ManagedIdentity` | Azure assigns an identity to the host, for example an Azure VM | Leave **Client ID** blank for the system-assigned identity or enter the user-assigned identity's client GUID. |
| `ServicePrincipal` | Other hosts with access to Microsoft Entra | Set **Tenant ID** and **Client ID** to the directory and application GUIDs. Inject `SUPER_APPINSIGHTS_CLIENT_SECRET` from your deployment secret store or supply a secure workflow credential. |

For a workflow credential, use a variable populated by **Get Credential**. Map the
`SecureString` to `Super.AppInsights.ClientSecret` in the **Credentials** input of
**Super Initialize**. Alternatively, set `SUPER_APPINSIGHTS_CLIENT_SECRET` to a
reference such as `asset:MonitorCredential` and map the secure value to
`MonitorCredential`. The client reads a secret only for service principal authentication.
It ignores plaintext credential defaults in Studio or the machine file. Each workflow
uses its own service principal sender. The Azure credential needs the secret as text in
process memory.

Keep tokens and secrets out of project settings, connection strings, XAML, logs and packages.
Isolate the Robot account and process from untrusted workflows, which can read its environment.
Restart the executor after rotating its environment. A missing secret or invalid mode leaves the
extension dormant. There is no fallback to local authentication. Allow the host's managed
identity endpoint or the appropriate Entra login service. Token requests use a separate
client with the same trust settings and no ingestion client certificate. A custom CA
bundle must cover both HTTPS destinations. Calls to the
[Azure instance metadata service](https://learn.microsoft.com/en-us/azure/virtual-machines/instance-metadata-service#proxies)
at `169.254.169.254` bypass the proxy. On an ingestion 401 or 403, check the execution
identity, role scope, cloud and local authentication policy.

Use the resource's regional HTTPS endpoint on port 443. In Entra modes, Super checks the cloud
before supplying the credential. Custom ingestion hosts and reverse proxy URLs require
`ConnectionString` mode. Keep the portal's `AADAudience`, including any trailing slash.
If absent, Super uses the exporter default for public Azure and selects the matching
[Azure Monitor audience](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/azure-monitor-rest-api-index)
for US Government or China.

| Cloud | Audience | Service principal authority |
| --- | --- | --- |
| Azure | `https://monitor.azure.com` | `login.microsoftonline.com` |
| US Government | `https://monitor.azure.us` | `login.microsoftonline.us` |
| China | `https://monitor.azure.cn` | `login.chinacloudapi.cn` and `login.partner.microsoftonline.cn` |

## Track Event

Use **Event Name** for a fixed label or an expression that returns a nonblank string.
Use **Event Properties** to add rows with a fixed key and a typed expression in each row.
The [Studio dictionary editor](https://docs.uipath.com/studio/standalone/2026.10/user-guide/designing-automations)
and [XAML example](../tests/Super.AppInsights.Activities.Tests/Workflows/Child.xaml) show the input format.
Track Event was absent from 1.0.1. In projects built from earlier source revisions,
replace the single `Properties` expression with rows in `EventProperties`. For example, in a C# host
the following activity adds a numeric value as a custom dimension.

```csharp
new TrackEvent
{
    EventName = "OrderPlaced",
    EventProperties = { ["ItemCount"] = new InArgument<int>(42) }
};
```

The [redaction rules](telemetry-capture.md) apply to explicit properties even with automatic
capture disabled. The default format reserves `WorkflowInstanceId` for the workflow GUID and `OperationId`
for the [run's TraceId](run-context.md). The latter is omitted when no dispatcher exists.
After Super Initialize the event also has Azure's native `operation_Id`, `operation_ParentId` and
`operation_Name`, so it appears in the [job's transaction](app-insights-transactions.md#fields-on-every-item).
Every Track Event names the process as `cloud_RoleName`, the computer as `cloud_RoleInstance` and the
process version as `application_Version`. A [caller that does not record its trace](app-insights-transactions.md#callers)
does not stop the event.
A Track Event step never generates a second automatic event for itself. Its named event
bypasses automatic sampling and can arrive before earlier buffered completions.

- If the workflow has a registered App Insights extension, Track Event uses it exclusively.
  The worker can export during a run. Root completion requests an immediate drain.
  A disabled or dormant extension stays inactive.
- Otherwise, the activity reads this Robot's settings and respects **Allowed extension types**.
  It creates a standalone sender on demand and flushes **once per call** within the configured
  wait budget. A late Super Initialize affects subsequent events only.
- Connection string and managed identity modes share one standalone sender per loaded
  copy of the package. Service principal mode keeps a separate sender per workflow and
  replaces it when a late initializer binds new configuration. A change
  in connection, authentication mode, client or tenant ID, storage choice, timeout or effective
  HTTP profile replaces it. Each workflow registers its own check even when reusing a sender.
  In-flight calls finish on their original sender. A workflow never uses another workflow's
  redaction rules. Restart the Robot after changing machine environment variables.
- Standalone sends wait behind an in-flight batch. Up to 512 events can wait in the queue.
  If the queue is full, the sender drops the new event and warns. A wait timeout leaves queued
  work eligible for delivery. Each workflow logs its first standalone delivery failure.
- An empty, disabled or excluded configuration produces one skipped-event warning per workflow
  when the Robot provides logging. Invalid configuration can also produce a diagnostic error.
  An empty result for Event Name logs an error and sends nothing. A missing required argument
  fails validation before execution.

For intentional standalone use, check the [analyzer setting](../README.md#track-event-without-automatic-monitoring)
before publishing. Keep the default error for workflows that depend on automatic monitoring.

## Legacy events

**Project Settings → App Insights → Legacy events** sends the custom event per activity of version 1 next to
the [new telemetry](app-insights-transactions.md). It is off by default and lasts for version 2 only. See
[the migration and its cost](app-insights-transactions.md#move-from-the-events-of-version-1).

With **Legacy events** on and **Use versioned dimensions** off, keep the existing
[customEvents query](../README.md#queries-on-legacy-events). Each exported completion has `ActivityName`, `ActivityId`, `ActivityType`, `ActivityInstanceId`,
`State` and `WorkflowInstanceId`. The event name defaults to `Activity`. Its timestamp comes
from the terminal tracking record, even on replay. The optional `DurationMs` dimension
is a string in invariant culture and can include fractional milliseconds. Use `todouble`
when [querying durations](../README.md#activity-duration). Activities already running before
a reload have no matching start in the new dispatcher.

Enable **Use versioned dimensions** to switch to [telemetry conventions 1.2.0](telemetry/1.2.0.md).
This changes keys in `customDimensions` and sends the job GUID when the dispatcher has one.
For programmatic use, set `AppInsightsSettings.UseVersionedDimensions` to `true`.
The table, event names and timestamps stay the same. Track Event chooses the format for
each call even when several workflows share a standalone sender.

For a custom [event sink](../src/Super.AppInsights.Activities/IAppInsightsEventSink.cs),
implement the three-argument `TrackEvent` overload to receive the original UTC `eventTime`.
The default implementation forwards the name and dimensions to the existing two-argument
method. Explicit Track Event calls still use that method on custom sinks. The built-in
exporter timestamps explicit events at submission so time spent in the queue is excluded.

In either format, caller keys beginning with `uipath.` or `io.github.marius_bughiu.super.`
gain the prefix `io.github.marius_bughiu.super.property.`. Versioned events use that prefix for
all caller keys. In legacy events, Super also prefixes reserved routing and identity keys with
`super.property.`. This applies
to `microsoft.*`, `ai.*`, `super.property.*`, `{OriginalFormat}`, `enduser.id`, `enduser.pseudo.id`
and `user_agent.original`. Update queries that read those explicit properties.

A name, key or value that is too long for Azure Monitor arrives [shortened, with a marker and its original
length](app-insights-transactions.md#long-names-and-values). Only the [volume policy](volume-control.md) selects events. The
exporter uses sampling ratio 1.0, keeps events from unsampled traces and has no limit per second. The
[daily cap and the throttling](app-insights-transactions.md#daily-cap-and-throttling) of the resource still apply.

## Delivery settings by Robot

Check `sinks` on the [startup line](diagnostics.md) for `AppInsights`. A disabled or
dormant extension can appear in the inventory without an active sender. To inspect
delivery during a run, read the `AppInsights` entry in `Status.Sinks` with
**Get Super Status**. After the run, check `Super run summary` for queue drops
(`SUPER-D008`) or failed batches (`SUPER-D009`). One failed batch counts every event
in that batch as failed, even if Azure accepted some. Verify ingestion separately.

The [shared delivery worker](sink-delivery.md) gathers up to 512 items per batch,
allowing up to 100 ms for a partial batch to fill. A registered extension can queue
another 12,288 items, with 64 places kept for the request. A custom sink has 64 per batch and
4,096 in the queue. The standalone Track Event queue holds 512.
A full queue rejects the newest event and warns. Custom hosts can inspect
`AppInsightsActivityExtension.DroppedEventCount`. Each batch hands events to the SDK in order,
then checks the flush result before starting the next batch. Azure Monitor owns retry
and optional offline storage. Super does not replay a whole batch after an HTTP rejection.

Choose **Flush timeout (seconds)** for the job's latency budget. The range is 1–30 and the
default is 5. These are starting points for measurements on each host. Super does not detect
the Robot type. The timeout bounds the workflow wait. A send may continue after it expires.

| Robot | Starting budget | Allow offline storage |
| --- | --- | --- |
| Attended or interactive Studio | 1–2 seconds | Off to avoid keeping local copies |
| Unattended with a persistent, protected profile | 5 seconds | Opt in if local retention is permitted |
| Container or serverless with an ephemeral profile | 5–10 seconds within the host's termination window | Off unless the same identity can reuse a protected volume |

**Allow offline storage** defaults to off. When enabled the exporter can write **readable event
data**, including explicit properties and captured arguments, under the Robot account's local
application data directory in `Super.Activities/AppInsights/<hash>`. Protect the directory with
account permissions and encrypted storage. The hash separates connection and identity settings.
The default HTTP profile keeps the existing directory. Non-default profiles also partition
replay by outbound settings such as proxy, trust anchors, client certificate and timeouts.
Rotating only the proxy password leaves that directory unchanged.
The SDK adds a subdirectory for the user, application and resource. Use the same settings, account
and installation to retry after an outage. Changes can strand a backlog. Disabling storage stops
new use of the files and leaves old files on disk. Stop the sender before removing retired queues
under your retention policy.

The [exporter](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Monitor.OpenTelemetry.Exporter_1.10.0/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/README.md)
limits a store to 50 MiB. Ingestion rejects events older than 48 hours. A later run must stay
alive long enough to retry. Disk failures, a full queue, expired events and forced termination can
lose data. A retry can duplicate events. The SDK also sends
[usage statistics](security/M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds) to Microsoft
through independent HTTP clients outside Super's proxy and trust settings. To turn them off for the
executor, set `APPLICATIONINSIGHTS_STATSBEAT_DISABLED=true` and
`APPLICATIONINSIGHTS_SDKSTATS_DISABLED=true` before launch. Leave the SDK's multi-endpoint
routing switch off. Super uses one destination per workflow.

## Verification

Review the [exporter decision and release checks](app-insights-exporter.md) before rollout.

[Transaction tests](../tests/Super.AppInsights.Activities.Tests/TransactionTests.cs) decode the requests,
dependencies, exceptions and events of whole jobs.
[Configuration tests](../tests/Super.AppInsights.Activities.Tests/ConfigurationTests.cs)
cover environment precedence, credential isolation, asset failures and operational switches.
[Registration tests](../tests/Super.AppInsights.Activities.Tests/RegistrationTests.cs) send to
a local receiver using the original settings key. [Delivery tests](../tests/Super.AppInsights.Activities.Tests/DeliveryTests.cs)
check the SDK's selected destinations and capture events in memory. [Validation tests](../tests/Super.AppInsights.Activities.Tests/ConnectionTests.cs)
cover the length limit and diagnostic messages. [Sender tests](../tests/Super.AppInsights.Activities.Tests/AzureMonitorEventSinkTests.cs)
use synthetic tokens. [Outbound tests](../tests/Super.AppInsights.Activities.Tests/OutboundDeliveryTests.cs)
exercise a local forward proxy, standalone reuse and separate per-run checks.
[Offline replay](../tests/Super.AppInsights.Activities.Tests/OfflineReplayTests.cs)
simulates an outage and restart. These checks do not contact Azure.
