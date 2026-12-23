![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.AppInsights.Activities

Send UiPath activity completions and named business events to Azure Application
Insights. Use **Super Initialize** for automatic monitoring and **Track Event**
for a specific milestone, such as an order submission. Both appear in
`customEvents` in Application Insights Logs.

## Record activity completions

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   for the designer dependency. Install **M.Super.AppInsights.Activities** as a
   direct project dependency. It includes **M.Super.Extensions**.
2. In the Azure portal, copy the resource's connection string from **Overview**.
   Supply it as `SUPER_APPINSIGHTS_CONNECTION_STRING` or
   `APPLICATIONINSIGHTS_CONNECTION_STRING` in the job environment. Both override
   the **Project Settings → App Insights → Connection string** default for Debug
   and Runtime. Leave **Capture arguments** off for your first run.
3. Place **Super Initialize** first in every XAML entry point, including test
   cases. On the Robot startup line, look for `AppInsights` in `sinks` and
   `Super.AppInsights.Activities.AppInsightsActivityExtension` in `extension inventory`.
   A dormant extension can still appear in the inventory.

Use the [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md)
to supply asset references, isolate credentials and disable monitoring per deployment.
Both automatic events and standalone Track Event calls honor `SUPER_DISABLED` and
`SUPER_DISABLED_EXTENSIONS`.

For short successful runs, the [default volume policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/volume-control.md)
keeps the root and up to ten of the slowest other activities. It excludes nested
`Sequence` completions. A fault or a run lasting at least 30 seconds keeps all
eligible events within the configured limits. Track Event bypasses this selection
and can arrive before earlier activity completions.

With the default event name and dimensions, run this query to see recent
completions. `DurationMs` includes waits and is absent without a valid matching
start. Adding parent and child durations together counts some work twice.

```kusto
customEvents
| where name == "Activity" and isnotempty(customDimensions.ActivityInstanceId)
| project timestamp, workflow = tostring(customDimensions.WorkflowInstanceId),
          activity = tostring(customDimensions.ActivityName),
          state = tostring(customDimensions.State),
          elapsedMs = todouble(customDimensions.DurationMs)
| top 50 by timestamp desc
```

## Record a named event

Place **Track Event** at the business step. Set **Event Name** to the string
`"OrderSubmitted"`. In **Event Properties**, add a row with key `ItemCount` and
integer expression `3`. Look for this value with the default dimensions.

```kusto
customEvents
| where name == "OrderSubmitted"
| project timestamp, items = toint(customDimensions.ItemCount),
          workflow = tostring(customDimensions.WorkflowInstanceId)
```

Track Event can run alone. Without a registered extension, it reads the Robot
settings and waits up to the flush timeout on each call. **SUPER-001** defaults
to Error for a missing initializer. For projects using only explicit events,
lower it to Warning if project policy permits. With a registered extension,
Track Event uses that sender and respects its enabled state.

**Use versioned dimensions** changes both queries' property names and includes
the job GUID when available. In either format, caller keys starting with
`uipath.` or `io.github.marius_bughiu.super.` gain the prefix
`io.github.marius_bughiu.super.property.`. Review [telemetry conventions 1.2.0](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/1.2.0.md)
before switching. The package includes a field list and troubleshooting steps
under `content/docs/`. Studio versions that mirror these pages expose them at
`.local/docs/packages/M.Super.AppInsights.Activities/overview.md`.

## Upgrading from 1.0.1

Upgrade **M.Super.Extensions** and this package together. The former
**Instrumentation Key** setting retains its stored value under **Connection
string**. Replace bare keys with the resource's full regional string. Missing
or invalid settings leave the sender dormant. For Entra authentication and
custom host changes, see the [connection and migration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-connection.md).

To submit every eligible completion immediately, set **Project Settings → Super
Extensions → Volume policy** to `{"successPercent":100,"exclude":[]}`. Activity
rules, rate limits and queue capacity still apply.

## Check the network route

The built-in sender uses **Super Extensions → Outbound HTTP** for ingestion and
offline retries. The defaults use .NET's system proxy and trust settings. See the
[outbound HTTP guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md)
for forward proxies, custom trust and client certificates. The Azure SDK's
[Statsbeat diagnostics](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-exporter.md#http-transport)
use independent clients.

Run **Check Super Connections** after **Super Initialize** or the first standalone
**Track Event**. Inspect `Connectivity` on the `AppInsights` entry in `Status.Sinks`.
The check sends a HEAD request to the ingestion path. A reply confirms network
reachability only. **Get Super Status** reads the last result without another request.

## Delivery and privacy

Delivery is best effort. A worker exports up to 64 events per batch. The queue
holds 4,096 pending events for a registered extension or 512 for standalone
Track Event. A full queue drops new events. Custom hosts can check `DroppedEventCount`.
At run completion the default flush wait is five seconds. Check `AppInsights` in
`Super run summary` for dropped, failed and pending events. During a run, use
**Get Super Status** from **M.Super.Extensions** to read the same counters.
The [diagnostics guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/diagnostics.md)
explains the codes. Verify ingestion in Application Insights Logs.

An executor that preloads DiagnosticSource 6 or 8 may fail to load the Azure Monitor
exporter. Live Robot and Azure ingestion checks are pending. Windows-Legacy is unsupported.
Review the [runtime comparison](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-exporter.md)
and [compatibility matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md).

Track Event sends explicit properties even with automatic capture off. Super
excludes Track Event inputs and nested expression results from automatic
argument capture. The run's redaction policy checks event names and values
before export, including standalone calls. In `drop` mode a match in the event
name skips the event. A match in a text property omits that property.

To restrict explicit properties to the `ItemCount` row in the example, set
`Super.Extensions.RedactionPolicy` to
`{"id":"orders","mode":"mask","allowListOnly":true,"properties":["ItemCount"]}`.
This also requires explicit argument lists in activity rules for automatic
capture. Workflow correlation fields remain available.

Detectors can miss sensitive data. Keep it out of names, properties and free
text. Read the
[capture rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-capture.md)
before enabling argument capture. See [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
if sensitive data may have been sent.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.AppInsights.Activities.dll` against the release workflow and commit.
