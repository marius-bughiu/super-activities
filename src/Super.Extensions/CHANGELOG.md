# M.Super.Extensions

## Migration from 1.0.1

- Super Initialize accepts Configuration and Credentials. Environment and asset bindings
  override defaults. Use SUPER_DISABLED or SUPER_DISABLED_EXTENSIONS to suspend tracking.
- Install M.Super.Extensions.Abstractions with this runtime. NuGet restores it automatically.
  Existing IActivityExtension plugins continue to work. New observers can opt into SUPEREXP001.
  ISink, SinkEvent, SuperExtensionAttribute, ActivityState and RunOutcome keep their namespace
  and are forwarded to the contract assembly.

- Declare extensions with SuperExtensionAttribute and install them as direct dependencies.
  Custom hosts replace global Register and Clear calls with UseSuperExtensions per workflow.
  Legacy SuperRuntime setters are gone. Use context.Run and SuperExtensions.ContextForRun.
- Place Super Initialize first in every XAML entry point for SUPER-001. Check the attachment
  path at startup and after reload. Buffered records omit argument values.
- Prefer OnActivityStarted and OnActivityClosed for timestamped callbacks. OnBeforeExecute,
  OnAfterExecute, SuperRuntime and the legacy attached-property APIs are obsolete.
- Select Additional events for workflow observers. Use Activity rules and context.Settings
  for per-activity configuration. Review capture filters for implementation activities.
- The package adds telemetry conventions 1.0.0 and local Studio reference pages.
- SinkPipeline delivers redacted string snapshots in ordered batches with bounded queues,
  retries, counters and drain deadlines. IStaticActivityFilter opts into cached matching.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
