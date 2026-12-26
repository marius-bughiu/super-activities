![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.AppInsights.Activities

Send each UiPath job to Azure Application Insights as one transaction. The job is
a request, each selected activity a dependency and each fault an exception. Use
**Super Initialize** for this automatic monitoring and **Track Event** for a
specific milestone, such as an order submission.

**Upgrading?** Version 1 sent one custom event per activity. Those events are off
by default. See [Upgrading from 1.0.1](#upgrading-from-101) first.

## Record jobs

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   for the designer dependency. Install **M.Super.AppInsights.Activities** as a
   direct project dependency. It includes **M.Super.Extensions**.
2. In the Azure portal, copy the resource's connection string from **Overview**.
   Supply it as `SUPER_APPINSIGHTS_CONNECTION_STRING` or
   `APPLICATIONINSIGHTS_CONNECTION_STRING` in the job environment. Both override
   the **Project Settings → App Insights → Connection string** default for Debug
   and Runtime. Leave **Capture arguments** off for your first run.
3. Place **Super Initialize** first in every XAML entry point, including test
   cases. Under **Additional events** select **Activity hierarchy** and **Activity
   faults** for exact nesting and exceptions. On the Robot startup line, look for `AppInsights` in `sinks` and
   `Super.AppInsights.Activities.AppInsightsActivityExtension` in `extension inventory`.
   A dormant extension can still appear in the inventory.

Use the [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md)
to supply asset references, isolate credentials and disable monitoring per deployment.
Both automatic events and standalone Track Event calls honor `SUPER_DISABLED` and
`SUPER_DISABLED_EXTENSIONS`. The standard variable `OTEL_SDK_DISABLED=true` also turns
this package off, with one warning.

For short successful runs, the [default volume policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/volume-control.md)
keeps the root and up to ten of the slowest other activities. It excludes nested
`Sequence` completions. A fault or a run lasting at least 30 seconds keeps all
eligible events within the configured limits. Track Event bypasses this selection
and can arrive before earlier activity completions.

Run this query to see recent jobs. Open one under **Performance** or **Failures**
to see its activities as a tree.

```kusto
requests
| project timestamp, job = name, success, outcome = resultCode, duration, operation_Id
| top 50 by timestamp desc
```

A job that pauses sends a request with the outcome `Unfinished` and another one after it
resumes, with a link to the first. `success` is true for the unfinished one, so leave it out
of success rates.

A fault that a Try Catch handles gives an exception with `fault.handled` set to
`true` and a successful request. All items carry the same operation ID, the process
name and version and the name of the computer. A job continues the trace of its
caller. If the caller does not record that trace, only custom events leave. The
[transaction guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md)
has the fields, more queries and the effect on cost.

For a workbook, query functions and alert rules, an administrator deploys the Azure template in
`tools/azure-monitor` of this package. The alert rules are off by default and cost money when they are on.
The [workbook guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-workbook.md)
has the steps, the functions and the limits. Nobody has deployed the template or run its queries in Azure yet.

## Record a named event

Place **Track Event** at the business step. Set **Event Name** to the string
`"OrderSubmitted"`. In **Event Properties**, add a row with key `ItemCount` and
integer expression `3`. Look for this value with the default dimensions.

```kusto
customEvents
| where name == "OrderSubmitted"
| project timestamp, items = toint(customDimensions.ItemCount), operation_Id
```

Track Event can run alone. Without a registered extension, it reads the Robot
settings and waits up to the flush timeout on each call. **SUPER-001** defaults
to Error for a missing initializer. For projects using only explicit events,
lower it to Warning if project policy permits. With a registered extension,
Track Event uses that sender and respects its enabled state.

**Use versioned dimensions** changes the property names of custom events and includes
the job GUID when available. In either format, caller keys starting with
`uipath.` or `io.github.marius_bughiu.super.` gain the prefix
`io.github.marius_bughiu.super.property.`. Review [telemetry conventions 1.2.0](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/1.2.0.md)
before switching. The package includes a field list and troubleshooting steps
under `content/docs/`. Studio versions that mirror these pages expose them at
`.local/docs/packages/M.Super.AppInsights.Activities/overview.md`.

## Upgrading from 1.0.1

**The custom event per activity is off by default.** If queries, alerts or
workbooks read `customEvents` with the name `Activity`, keep the events on. Either set
`SUPER_APPINSIGHTS_LEGACY_EVENTS=true` on the Robots before you deploy, or upgrade in
Studio and set **Project Settings → App Insights → Legacy events** to true before you
publish. Version 1 does not have this setting. Jobs then send both forms, which costs
more. Move the queries with the [migration table](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md#move-from-the-events-of-version-1),
then turn the setting off. Version 3 will remove it. Track Event does not change.

**Select Activity hierarchy and Activity faults under Additional events on every
existing Super Initialize.** Without them no exceptions arrive, nesting can be wrong
and each job logs a `SUPER-D010` warning that names `Faults, Hierarchy`.

An activity takes about 2.3 times the data of version 1 before compression, or 3.8 times
with both forms. The default volume policy sends far fewer activities of short successful
jobs. See [volume and cost](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md#volume-and-cost).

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
for forward proxies, custom trust and client certificates. The Azure SDK also sends
[usage statistics](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds)
to Microsoft through its own clients. Two environment variables stop this extra traffic.

Run **Check Super Connections** after **Super Initialize** or the first standalone
**Track Event**. Inspect `Connectivity` on the `AppInsights` entry in `Status.Sinks`.
The check sends a HEAD request to the ingestion path. A reply confirms network
reachability only. **Get Super Status** reads the last result without another request.

## Delivery and privacy

Delivery is best effort. A worker exports up to 512 items per batch. The queue
holds 12,288 pending items for a registered extension or 512 for standalone
Track Event. A full queue drops new items. Custom hosts can check `DroppedEventCount`.
At run completion the default flush wait is five seconds. Check `AppInsights` in
`Super run summary` for dropped, failed and pending events. During a run, use
**Get Super Status** from **M.Super.Extensions** to read the same counters.
The [diagnostics guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/diagnostics.md)
explains the codes. Verify ingestion in Application Insights Logs.

A value over 8,192 characters or a key over 150 arrives shortened with a marker. A
`.length` dimension has the original number of characters. Prompts and answers under seven
standard `gen_ai.*` names can have 262,144 characters. See
[long names and values](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md#long-names-and-values).

An executor that preloads DiagnosticSource 6 or 8 may fail to load the Azure Monitor
exporter. Live Robot and Azure ingestion checks are pending. Windows-Legacy is unsupported.
Review the [runtime comparison](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-exporter.md)
and [compatibility matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md).

Exceptions have a type but no message unless you turn on **Capture exception
messages**. No setting sends a stack trace.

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

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.AppInsights.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.AppInsights.Activities.dll` against the release workflow and commit.
