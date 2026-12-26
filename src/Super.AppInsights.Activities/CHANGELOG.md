# M.Super.AppInsights.Activities

## Migration from 1.0.1

- Requests, dependencies, exceptions and events name the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md),
  if there is one, as `policy.id`, `policy.version` and `policy.sha256`.
- **Each job is now one [transaction](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md)**
  with a request for the job and a dependency for each selected activity. **The custom event per
  activity is off by default.** Queries on `customEvents` with the name `Activity` return no new rows
  until you set **Legacy events** or `SUPER_APPINSIGHTS_LEGACY_EVENTS`. The setting lasts for version 2.
  Version 3 will remove it. A dependency has about 2.3 times the size of an event of version 1, and both
  forms together about 3.8 times. See the migration table.
- **Faults become exceptions only if you select Activity faults** under **Additional events** on Super
  Initialize. Select **Activity hierarchy** too for exact nesting. Existing workflows have neither, so each
  job logs a `SUPER-D010` warning until you change them.
- [Custom spans](https://github.com/marius-bughiu/super-activities/blob/main/docs/custom-spans.md#application-insights) of M.Super.OpenTelemetry.Activities become dependencies, custom
  events and exceptions. A workflow that contains one of these activities, or Link Trace From Item, records faults
  and hierarchy for the whole job without a selection, so all its exceptions arrive.
- `tools/azure-monitor` has a [Bicep template](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-workbook.md) with a
  workbook, query functions and alert rules for failed jobs, silent processes and the daily cap. The rules are off by default and
  cost money when they are on. Nobody has deployed the template or run its queries in Azure yet.
- A suspended job sends one request for each part, with the operation ID of the first and a link to the part before.
  All but the last have the result code `Unfinished`. `run.segment` is the
  [number of the part](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#segments).
  Versioned custom events have it too, from the second part on.
- Names, keys and values that are too long for Azure Monitor arrive [shortened with a marker and a `.length`
  dimension](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-transactions.md#long-names-and-values).
  Before, the exporter cut values without a mark and dropped dimensions with a key over 150 characters.
  The run summary counts them as `truncated`.
- `OTEL_SDK_DISABLED=true` in the environment turns the package off with one warning.
- Track Event and all other custom events carry the operation ID of the job, the process name as cloud
  role, the computer as role instance and the application version.
- A job continues the trace of its [caller](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md).
  If the caller does not record it, only custom events leave.
- **Capture exception messages** adds filtered messages to exceptions. It is off by default. Stack
  traces are never sent.
- [Flight recorder](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
  snapshots can be submitted as explicit events. Dormant, disabled and full
  senders report that the record was declined.

- Projects using the optional [Guardrails activities](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md)
  with Super Initialize can send decision events containing hashes and lengths.
  Treat these identifiers as sensitive.
- When the [Audit package](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md)
  is active, an enabled sink sends job identity, host, package, assembly and drift
  records as explicit events. Activity sampling does not suppress these events.
- Azure Monitor ingestion and replay now use the [shared HTTP settings](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md).
  Non-default profiles use separate offline directories. **Check Super Connections**
  records ingestion reachability for **Get Super Status**. Review the
  [SDK transport limits](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-exporter.md#http-transport)
  before enforcing a proxy policy.
- Workflow submissions now contribute to the `AppInsights` delivery counters in
  [Get Super Status and the run summary](https://github.com/marius-bughiu/super-activities/blob/main/docs/diagnostics.md).
- Short successful runs now keep the root and up to ten of the slowest other activities.
  Track Event can arrive first. To submit all eligible completions immediately, set
  [Volume policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/volume-control.md)
  to `{"successPercent":100,"exclude":[]}`. Rate limits still apply.
- Automatic events and Track Event use per-run settings and operational disable switches.
  SUPER_APPINSIGHTS_CONNECTION_STRING and APPLICATIONINSIGHTS_CONNECTION_STRING take
  precedence over the existing Studio setting. Supply service principal secrets through
  the job environment or the Credentials input on Super Initialize.
- NuGet now restores M.Super.Extensions.Abstractions through M.Super.Extensions.
  Deploy all three assemblies together. The batch contract move preserves the event format.
- Upgrade M.Super.Extensions first. Replace global registration with the per-workflow
  AppInsights.Create API in custom hosts. The Azure Monitor OpenTelemetry exporter replaces
  the classic SDK. Implement IAppInsightsEventSink in place of supplying TelemetryConfiguration.
- The Connection string setting now validates its value. Authentication supports Microsoft Entra ID.
  Keep capture off until you review the new filtering and redaction rules.
- Automatic events use the completion time and include DurationMs with a matching start.
- Custom sinks now receive TrackEvent and Flush serially on a worker. Check DroppedEventCount
  for queue rejections and call Flush before inspecting a custom sink after a manual send.
  After disposal, DeliveryCompletion signals when a caller-owned sink can be released.
  Use OnActivityStarted and OnActivityClosed for direct calls to the extension.
- Track Event supports standalone use. Move Properties from earlier development builds
  to typed EventProperties rows. Check reserved caller keys in both dimension formats.
- Event names, captured arguments and explicit properties now pass through mandatory
  value detectors before export. Review queries that rely on matching original text.
  Drop mode skips an event when its name matches a detector.
- Automatic argument capture now skips Track Event and its input expressions, including
  their output values. Use the filtered explicit event to inspect selected properties.
- Use versioned dimensions to opt into namespaced keys and job GUIDs when available.
  They carry the schema version 1.2.0. See the local Studio reference for both query
  formats and troubleshooting.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.AppInsights.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
  It names the two variables that stop the requests that the Azure SDK makes on its own.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
