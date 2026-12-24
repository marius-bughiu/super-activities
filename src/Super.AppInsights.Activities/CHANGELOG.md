# M.Super.AppInsights.Activities

## Migration from 1.0.1

- Events of a resumed job keep the operation ID of its first part. With versioned dimensions they also have
  `run.segment`, the [number of the part](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#segments).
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

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
