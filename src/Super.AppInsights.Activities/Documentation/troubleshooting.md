# Troubleshooting Application Insights

## No events with the name Activity

Version 2 sends requests, dependencies and exceptions instead. Query `requests`, or set
**Legacy events** to true while old queries still need the events.

## Wrong nesting or no exceptions

Look for `SUPER-D010` in the Robot log. Select **Activity hierarchy** and **Activity
faults** under **Additional events** on Super Initialize.

## No requests or dependencies

1. Check that **Super Initialize** runs first in the active XAML entry point.
   Without initialization the project sends no automatic telemetry. A successful
   standalone [Track Event](activities/TrackEvent.md) only verifies the explicit path.
2. Check the job environment and machine settings for `SUPER_DISABLED` and
   `SUPER_DISABLED_EXTENSIONS`. A `SUPER-D020` warning that names `OTEL_SDK_DISABLED` means
   that this variable of the Robot process turns App Insights off, including Track Event. Check `extension inventory` on the Robot startup line.
   If App Insights is missing, check the direct dependency in `project.json` and **Allowed extension
   types** in Super Extensions settings. A restricted list must include
   `Super.AppInsights.Activities.AppInsightsActivityExtension` with that exact case.
3. Check which source supplied **Enabled** and **Connection string** in the
   Verbose log. Deployment overrides take precedence over the
   [Studio defaults](settings.md). A blank or invalid connection leaves
   the extension dormant even if the inventory lists it. Look for `AppInsights`
   in `sinks` on the same startup line. A bare instrumentation key uses global
   ingestion. Use the complete string from the resource's Overview.
4. Check **Activity rules** and **Volume policy** in Super Extensions. Invalid
   policy JSON disables automatic telemetry. The default policy can hold activities
   until workflow completion. For immediate submission including nested sequences,
   use `{"successPercent":100,"exclude":[]}`. Rules and rate limits still apply.
5. In the destination resource, use the [query for the selected dimensions](telemetry-schema.md)
   and check the time range.
6. Look for `does not record this trace` in the Robot log. A caller can turn the trace
   of a job off. Custom events still arrive.
7. `SUPER-D020` with `System.Diagnostics.DiagnosticSource` in its text means that the
   Robot loaded a version of this library that cannot carry requests. The package then
   sends legacy events.

## Named events missing

A disabled or dormant registered extension skips Track Event. The activity
cannot bypass the allowed extension list. A missing **Event Name** fails
validation. An expression returning a blank name logs an error and skips the send.
Review the first skipped-event warning in the Robot log. Also check the
Verbose `redaction policy=` summary for detector counts. In `drop` mode, a
match in an automatic or explicit event name skips that event before queueing.
Choose a fixed business name without sensitive data.

## Check the ingestion route

After **Super Initialize** or the first standalone **Track Event**, run
**Check Super Connections**. Find `AppInsights` in the output `Status.Sinks`.
Its `Connectivity` is null until a check completes. **Get Super Status** reads
the last result without repeating the request.

Check `CheckedAt` for the UTC time and `Stage` for the last network step.
For `Dns`, `Proxy` or `Tls`, review the destination and **Outbound HTTP** in
Super Extensions. For `Http`, check `StatusCode` when available. A 405 with
`Reachable` true means the server replied but refused HEAD. The check uses
the ingestion proxy and TLS settings. It sends no event body or Entra token.
Verify event delivery in Application Insights Logs.

## Delivery counters and warnings

After **Super Initialize**, use **Get Super Status** from **M.Super.Extensions**
to read the `AppInsights` entry in `Status.Sinks`. Automatic events awaiting
selection have yet to enter the queue. Check `Super run summary` after the run.

- `dropped` counts rejected submissions. For `SUPER-D008`, check redaction,
  queue capacity and shutdown timing.
- `failed` counts events in failed batches. For `SUPER-D009`, check the send
  warnings and the destination.
- `pending` counts queued or in-flight events. They can finish after the summary.
- `truncated` appears if names, keys or values were too long and arrived shortened. A
  workflow without Super Initialize logs `SUPER-D031` instead. Look for dimensions whose key
  ends with `.length`.

For extra detail, set `SUPER_DIAGNOSTICS=1` in the job environment and enable
Verbose logging on a test run.

For HTTP 401 or 403, check the resource's authentication policy. An Entra-only
resource requires **ManagedIdentity** or **ServicePrincipal** and the
**Monitoring Metrics Publisher** role for the sending identity. Both modes
still need the connection string.

For timeouts, check outbound HTTPS access from the Robot to the ingestion
endpoint. **Flush timeout (seconds)** bounds the workflow's wait. A send can
finish later, and stopping the process can lose events. **Allow offline storage**
defaults to off. Enabling it can leave readable event data on disk.
Changing the HTTP profile can leave pending files in the prior directory.

## Host checks

The target hosts are Studio Desktop and Robot. UiPath CLI packaging and
in-process tests do not establish live Studio designer behavior, Robot execution
or Azure ingestion. Verify the destination and delivery on the deployment host
with synthetic data before production use.
