# M.Super.Extensions

## Migration from 1.0.1

- The dispatcher gives the messages of Log Message activities to M.Super.OpenTelemetry.Activities if a project
  [turns them on](https://github.com/marius-bughiu/super-activities/blob/main/docs/logs.md). The new code is `SUPER-D057`.
- Super [masks secret values](https://github.com/marius-bughiu/super-activities/blob/main/docs/secret-masking.md) that a workflow reads with Get Credential,
  Get Secret and similar activities, wherever they occur in arguments, names, exception messages and events. Values of 8 characters
  or more become `[redacted:secret]`. The credentials in the settings of Super count too, such as the header values for
  OpenTelemetry. New codes are `SUPER-D053` to `SUPER-D055`.
- `SuperCode.RecordMetric` and `SuperCode.IncrementCounter`, also on `CodedRun`, record [metrics](https://github.com/marius-bughiu/super-activities/blob/main/docs/metrics.md) in coded
  workflows for M.Super.OpenTelemetry.Activities. The enum `MetricInstrument` and the names of the metrics in
  `TelemetryConventions` are new.
- One [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md) for all robots. The operator names an Orchestrator
  asset, a bucket file or a local file and the trusted keys. The policy stands above all other settings and can only make them
  stricter. An invalid value of a project stays invalid. An invalid policy, or one that cannot be read, gives a warning and an
  event, and with `Super.Policy.FailMode` `Closed` it fails the job. So does a run that cannot attach while a policy applies.
  Get Super Status, records and events name the policy. New codes are `SUPER-D036` to `SUPER-D038`.
- The API key of the [OpenTelemetry presets](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry-backends.md)
  is a credential. Super ignores a literal in the project settings, and SUPER-006 reports it.
- The project setting **Test profile** turns on fault injection and whole-run recordings for tests. It is off by
  default. Each run with it logs a warning, and only Project Settings can turn it on. See the
  [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/testing-activities.md#turn-on-the-test-profile).
- The span tree accepts [custom spans](https://github.com/marius-bughiu/super-activities/blob/main/docs/custom-spans.md) from M.Super.OpenTelemetry.Activities. The enum `SpanKind`
  is new. The message of an exception from a private activity now stays out also if another activity throws it again or
  records it or one of its inner exceptions.
- [AI audit records](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-audit-records.md)
  for custom activities, extensions and coded workflows. Fill in an `AiCall` and pass it to
  `SuperExtensions.TryRecordAiCall` or `SuperCode.TryRecordAiCall`. The new project setting
  **AI text previews** is off by default. `IRunRecordSink` implementations also receive these records.
- [AI budgets](https://github.com/marius-bughiu/super-activities/blob/main/docs/ai-usage.md) of M.Super.Governance.Activities use the calls that you pass to `TryRecordAiCall`.
  **Get AI Usage Summary** throws `AiBudgetExceededException` when a budget is used up. Catch it to go on without AI. `TelemetryConventions`
  names the usage attributes on the job span.
- [Trace context](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md)
  connects a job with its caller, with HTTP services, other jobs and queue items. Super Initialize
  reads the inputs **Trace parent** and **Trace state**, the arguments `in_TraceParent` and
  `in_TraceState` or the variables `TRACEPARENT` and `TRACESTATE`. New activities are **Get Trace
  Context**, **Inject Trace Context** and **Link Trace From Item**. `RunContext.TraceId` is the
  caller's trace ID if there is one. SUPER-008 accepts Inject Trace Context as evidence.
- [Suspended jobs](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#persistence)
  keep their trace. `RunContext` has `Segment`, `SegmentId` and `PreviousSegmentId`. The saved workflow
  contains a few plain values and no telemetry object. Sinks get up to two seconds to send before a save.
- A workflow without Super Initialize [attaches by itself](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if it contains an activity that registers with Super and the caller passes a trace context in `in_TraceParent`.
  The setting **Automatic attach** can extend this to every such workflow or turn it off. Custom
  activities that call `RegisterConfiguration` in `CacheMetadata` take part too.
- The setting **Trace ID from job key** is on by default. Turn it off for random trace IDs.
- The [run summary](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-summary.md) of M.Super.Diagnostics.Activities waits at the end of a run
  until the other events have left. `TelemetryConventions` names its attributes on the job span. A span attribute
  can now be an integer.
- [Capture level override](https://github.com/marius-bughiu/super-activities/blob/main/docs/capture-level.md)
  selects one level for all activities of a run. Set `SUPER_EXTENSIONS_CAPTURE_LEVEL`, an asset
  or the new project setting. The machine file can cap the level or require a value.
  `context.Settings.Level` is the effective level.
- `SuperSinkStatus.Truncated` counts names and values that a destination received shortened. Application Insights fills it.
  The run summary shows it if it is not zero. A value that Super cuts never ends inside a replacement such as `[redacted]`.
- [Coded workflows](https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md)
  and other C# code report runs, scopes, steps and events with `SuperCode`. A source adapter
  connects it to `IBeforeAfterRun`. A run continues the trace of its caller, and
  `CodedRun.TraceParent` passes it on. `IRunRecordSink` implementations also receive the events
  of `SuperCode.Track`, which have no `Record` property.
- [Redaction](https://github.com/marius-bughiu/super-activities/blob/main/docs/redaction-policy.md)
  also masks passwords in connection strings and URLs, and tokens of more providers. All searches in one
  value share one second. Super withholds the texts that it has not checked by then.

- SUPER-005 now also recognizes Get Username/Password, and Get Credential from
  UiPath.Credentials.Activities. The rule had a type name for Get Username/Password that
  UiPath.System.Activities does not contain.

- A Robot log that hangs no longer keeps the [end of a run](https://github.com/marius-bughiu/super-activities/blob/main/docs/sink-delivery.md#waiting-and-shutdown)
  or the cancellation of the other sinks waiting.

- SUPER-006 also checks the token of the [Splunk destination](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md) and the secrets of the [Microsoft Sentinel destination](https://github.com/marius-bughiu/super-activities/blob/main/docs/sentinel.md).
  **Check Super Connections** can check several destinations of one extension.

- [OpenTelemetry traces](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry.md)
  use a span tree that this package builds once per run. SUPER-005 and SUPER-006 also
  check the capture switch and the headers setting of the OpenTelemetry package.

- Private and excluded containers withhold captured values and fault
  messages throughout their activity subtree. Siblings outside the
  container keep their own capture settings.

- Activity rules accept `securityEvent` to choose or suppress the
  [security event](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md)
  of a step. The rule has an effect with M.Super.Siem.Activities.

- The `type` of an activity rule and the type patterns of the volume policy also match
  a generic activity by its name without type arguments, such as `` InvokePowerShell`1 ``
  with its namespace. Check existing rules and patterns that contain such a name.

- With [failure snapshots](https://github.com/marius-bughiu/super-activities/blob/main/docs/failure-snapshot.md)
  enabled, the dispatcher collects filtered details at the fault source. It
  skips exception-valued arguments for all listeners to avoid duplicating
  messages through an input such as Throw.Exception.

- [Flight recorder](https://github.com/marius-bughiu/super-activities/blob/main/docs/flight-recorder.md)
  support includes an optional admission result for record sinks. Implement
  `IRunRecordSink.TryEnqueueRecord` if your sink can decline requests silently.

- [Load Configuration](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md)
  supplies file and asset layers to the workflow and its extensions.
  SUPER-001 accepts one loader immediately before Super Initialize in the entry Sequence.

- [Guardrails](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md)
  uses the shared settings reader and registered record sinks. Its activities
  suppress automatic capture of their arguments and child expressions.
- Use `RunContext.ProvenanceId` to correlate lifecycle callbacks with the optional
  [Audit package](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md).
  Implement `IRunRecordSink` on a sink extension to receive the filtered records.
- [Seven new Workflow Analyzer checks](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md)
  cover repeated initialization, isolated calls, persistence, capture settings,
  stored credentials, handoffs and display names. They default to Warning or Info.
  The sample Studio policy also requires a direct M.Super.Extensions dependency.
- [Super Scope](https://github.com/marius-bughiu/super-activities/blob/main/docs/super-scope.md)
  checks direct children before scheduling. Register an `ISuperScopeInterceptor` for policy
  checks, timing or bounded retries. Catch `SuperPolicyViolationException` for a denial.
  Read the enclosing scope with `SuperExtensions.ScopeForRun` or `ExtensionExecutionContext.Scope`.
- [Read jobs or Robot assets](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator.md)
  with `SuperExtensions.OrchestratorForRunAsync`. Only an explicit call uses an external application.
  NuGet brings in the portable client and the shared HTTP factory through M.Super.Extensions.Core.
- [Outbound HTTP](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md)
  supplies shared connection pools, proxy settings, TLS trust and client certificates.
  Run Check Super Connections to populate the optional per-sink connectivity result.
- [Get Super Status](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Extensions/Documentation/activities/GetSuperStatus.md)
  reads a `SuperStatus` snapshot. Use `SuperExtensions.StatusForRun(context)` in activities
  and `SuperExtensions.CurrentStatus` in callbacks. Check the
  [diagnostic codes](https://github.com/marius-bughiu/super-activities/blob/main/docs/diagnostics.md)
  and run summary for sink failures and disabled extensions. The extension inventory
  now appears on the successful startup line.
- `SinkPipeline.TryEnqueue` calls in completion callbacks share a [volume policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/volume-control.md)
  across destinations. Short successful runs keep the root and up to ten of the slowest
  other activities by default. Use `context.FlushOnCompletion` at the root and
  `context.Run.Volume` for live selection counters. Callback delivery continues during sampling.
- Arguments now contain read-only string snapshots. Remove casts to live input types.
  The built-in policy masks recognized values before callbacks and sink delivery.
  Use Redaction policy to drop or tokenize matches and require explicit allow-lists.
  Super Initialize and Track Event suppress automatic capture of their input expressions.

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
- The package adds telemetry conventions 1.2.0 and local Studio reference pages.
- SinkPipeline delivers redacted string snapshots in ordered batches with bounded queues,
  retries, counters and drain deadlines. The default queue holds 4,096 pending events.
  IStaticActivityFilter opts into cached matching.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.md)
  that lists the connections, data, local files, secrets and permissions of this package.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
