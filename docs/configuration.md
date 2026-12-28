# Configure Super per environment

Deploy one automation to multiple environments by setting values on the job or
Robot. Start a new job after a change. Each invocation gets its own settings
reader and cache.

## Start with the two operations switches

| Process variable or machine file key | Effect |
| --- | --- |
| `SUPER_DISABLED=true` | Skip initialization and discovery. Super Initialize reports `Disabled` and logs the reason once. Track Event also skips standalone delivery. |
| `SUPER_DISABLED_EXTENSIONS=Super.AppInsights.Activities.AppInsightsActivityExtension` | Skip only the App Insights extension, including standalone Track Event. Other extensions continue. |

Use `true` or `false` for the global switch. For individual extensions, list
case-sensitive, fully qualified implementation type names separated by commas or
semicolons. Use the names in the extension inventory, including the original
type of an adapted observer. Only the environment and the protected machine file
supply these switches. A process setting wins over the corresponding machine
setting. Project settings and workflow inputs cannot turn tracking back on.

The workflow engine can prepare a provider during validation. A disabled run
never binds it or replays buffered records. A host that installs its own dispatcher
gets the same switches before the first callback. Super's standalone activities,
such as Retry With Backoff, Poll Until and the validation activities, continue to
execute their workflow logic.

[Check Output Policy](guardrails.md) returns `Allowed = False` and
`output.invalid-policy` when the global switch disables its settings reader.
This keeps a stricter policy from silently falling back to defaults. The other
three Guardrails activities continue locally. Decision records are suppressed.

These switches also remove [Super Scope](super-scope.md) interceptors. A scope with no
registered interceptor runs every child normally. Check the inventory before relying on a policy.

The global switch also prevents **Load Configuration** from installing an
unchecked snapshot. It fails before reading files or calling Orchestrator.

[Get OAuth Token](oauth.md#network-settings) and [Send GraphQL Request](graphql.md)
fail under the global switch because they cannot read the approved proxy and trust
settings. If workflows depend on them, list the sinks in `SUPER_DISABLED_EXTENSIONS` to pause telemetry.
**Clear Token Cache** continues to work.
[Validate JWT](signing.md#keys) fails only if it needs to download a key set.

[Feature flags](feature-flags.md) from the setting are off under the global switch. The activities return their default values.

[MCP Client Scope](mcp.md) fails under the global switch because it cannot read its
allow-list and the network settings. No server starts and no request is sent.

[Coding Agent Scope](coding-agents.md) fails under the global switch because it cannot read what the
project permits. No agent starts.

The [coordination activities](coordination.md) ignore both switches. A job that skipped its
lock would work at the same time as the jobs that still wait for it, and without
[Run Once](run-once.md) it would repeat finished steps. [Rate limits and circuits](resilience.md) also stay on.
The [messaging activities](messaging.md) ignore both switches too, because they are part of the job's work.

## Choose a source

A [signed policy](signed-policy.md) of the operator stands above all sources. It can only make a setting stricter.

For each requested logical key the resolver uses the first applicable source.

1. **Process environment.** The Super variable wins over a sink's standard
   variable. The Robot process sees the effective job environment. Super cannot
   distinguish whether a variable came from the job or its parent process.
2. **Workflow values and named assets.** Supply the exact setting name in
   **Credentials** or **Configuration** on Super Initialize. A string such as
   `asset:Monitoring` requests a value by name. An asset binding takes priority
   over a literal machine or project default. If both store a reference, the
   machine binding wins. Credentials take precedence over plain inputs.
3. **Machine defaults.** Administrators can install a small JSON file on
   [Windows or Linux](machine-configuration.md). A missing file is fine.
   Invalid permissions or contents fail initialization.
4. **Optional file defaults.** [Load Configuration](configuration-activities.md)
   accepts a workbook, JSON or YAML and an environment overlay. When using it,
   provide overrides, assets and credentials at load time and leave both
   dictionaries on the initializer unset. The loader's **Overrides** take the
   place of workflow inputs in step 2. Prefixed assets follow overrides.
   Named references from the merged file follow machine bindings and precede
   project bindings. The same validated reader supplies workflows and sinks.
5. **Studio defaults.** Keep non-secret project defaults in
   [Activity Project Settings](https://docs.uipath.com/studio/standalone/2025.10/user-guide/configuring-activity-project-settings).
   Studio selects the Debug or Run value for the current execution.

An explicitly empty string overrides a lower default where the source supports
empty strings. An empty `OTEL_*` variable is the exception. It counts as unset, as
OpenTelemetry requires. A rejected setting or missing asset never selects a lower value.
One exception is a [capture level override that cannot be read](capture-level.md#when-the-override-cannot-be-read).
Super then uses the first readable default. A policy can still reject that default.
The resolver caches requested values. A later Super Initialize with new inputs
can replace a standalone reader created before binding. Subsequent initializers
after a successful binding keep the original selection while it remains valid.
If a later lookup fails, delivery pauses. A subsequent Super Initialize can
supply corrected inputs. It updates callback settings, capture rules and the
failure threshold together, keeping the existing extension instances. This
doesn't recreate clients that read configuration in their constructors. A reload obtains fresh
settings from the new host. Workflow-supplied dictionaries are not persisted by
Super. Use job variables or a provider for values required after reload.

A successful **Load Configuration** seals the workflow's selected inputs.
Super Initialize cannot replace those inputs, even after a later lookup fails.
Start a new run to correct a failed snapshot. The configured attach-failure
policy still applies.

## Map keys to environment variables

Use the original logical setting key in JSON and input dictionaries. Environment
names start with `SUPER_`, use underscores between components and words, and
preserve `APPINSIGHTS` and `OPENTELEMETRY` as one word. Use uppercase even on
case-insensitive hosts.

| Logical key | Environment name |
| --- | --- |
| `Super.AppInsights.InstrumentationKey` | `SUPER_APPINSIGHTS_CONNECTION_STRING`, then `APPLICATIONINSIGHTS_CONNECTION_STRING` |
| `Super.AppInsights.ClientSecret` | `SUPER_APPINSIGHTS_CLIENT_SECRET` |
| `Super.AppInsights.Authentication` | `SUPER_APPINSIGHTS_AUTHENTICATION` |
| `Super.AppInsights.CaptureArguments` | `SUPER_APPINSIGHTS_CAPTURE_ARGUMENTS` |
| `Super.AppInsights.CaptureExceptionMessages` | `SUPER_APPINSIGHTS_CAPTURE_EXCEPTION_MESSAGES` |
| [`Super.AppInsights.LegacyEvents`](app-insights-transactions.md#move-from-the-events-of-version-1) | `SUPER_APPINSIGHTS_LEGACY_EVENTS` |
| `Super.AppInsights.Enabled` | `SUPER_APPINSIGHTS_ENABLED` |
| [`Super.Diagnostics.FlightRecorder.Enabled`](flight-recorder.md) | `SUPER_DIAGNOSTICS_FLIGHT_RECORDER_ENABLED`, then `SUPER_FLIGHT_RECORDER` |
| [`Super.Diagnostics.FailureSnapshot.Enabled`](failure-snapshot.md) | `SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_ENABLED`, then `SUPER_FAILURE_SNAPSHOT` |
| [`Super.Diagnostics.RunSummary.Enabled`](run-summary.md#turn-it-on) | `SUPER_DIAGNOSTICS_RUN_SUMMARY_ENABLED` |
| [`Super.OpenTelemetry.Endpoint`](opentelemetry.md#settings) | `SUPER_OPENTELEMETRY_ENDPOINT`, then `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, then `OTEL_EXPORTER_OTLP_ENDPOINT` |
| `Super.OpenTelemetry.Headers` | `SUPER_OPENTELEMETRY_HEADERS`, then `OTEL_EXPORTER_OTLP_TRACES_HEADERS`, then `OTEL_EXPORTER_OTLP_HEADERS` |
| [`Super.OpenTelemetry.Preset`](opentelemetry-backends.md) | `SUPER_OPENTELEMETRY_PRESET` |
| `Super.OpenTelemetry.ApiKey` | `SUPER_OPENTELEMETRY_API_KEY` |
| [`Super.OpenTelemetry.Metrics`](metrics.md#settings) | `SUPER_OPENTELEMETRY_METRICS` |
| `Super.OpenTelemetry.MetricTemporality` | `SUPER_OPENTELEMETRY_METRIC_TEMPORALITY`, then `OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE` |
| [`Super.OpenTelemetry.Logs`](logs.md#settings) | `SUPER_OPENTELEMETRY_LOGS` |
| `Super.OpenTelemetry.MinimumLogLevel` | `SUPER_OPENTELEMETRY_MINIMUM_LOG_LEVEL` |
| `Super.OpenTelemetry.AllowPlainHttp` | `SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP` (environment or machine file only) |
| `Super.Extensions.FailureThreshold` | `SUPER_EXTENSIONS_FAILURE_THRESHOLD` |
| `Super.Extensions.FailJobOnAttachFailure` | `SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE` |
| `Super.Extensions.ActivityRules` | `SUPER_EXTENSIONS_ACTIVITY_RULES` |
| [`Super.Extensions.VolumePolicy`](volume-control.md) | `SUPER_EXTENSIONS_VOLUME_POLICY` |
| [`Super.Extensions.TraceIdFromJobKey`](trace-context.md#use-the-job-key) | `SUPER_EXTENSIONS_TRACE_ID_FROM_JOB_KEY` |
| [`Super.Extensions.AutomaticAttach`](workflow-attachment.md#attach-without-super-initialize) | `SUPER_EXTENSIONS_AUTOMATIC_ATTACH` |
| [`Super.Extensions.CaptureLevel`](capture-level.md) | `SUPER_EXTENSIONS_CAPTURE_LEVEL` |
| [`Super.Extensions.TestProfile`](testing-activities.md#turn-on-the-test-profile) | `SUPER_EXTENSIONS_TEST_PROFILE` (turns it off only) |
| [`Super.Extensions.OutboundHttp`](outbound-http.md) | `SUPER_EXTENSIONS_OUTBOUND_HTTP` |
| `Super.Extensions.ProxyPassword` | `SUPER_EXTENSIONS_PROXY_PASSWORD` (asset reference only) |
| `Super.Extensions.RedactionPolicy` | `SUPER_EXTENSIONS_REDACTION_POLICY` |
| `Super.Extensions.RedactionHmacKey` | `SUPER_EXTENSIONS_REDACTION_HMAC_KEY` |
| [`Super.Extensions.AiPreviews`](ai-audit-records.md#turn-on-previews) | `SUPER_EXTENSIONS_AI_PREVIEWS` |
| [`Super.Audit.Trail.Enabled`](audit-trail.md#settings) | `SUPER_AUDIT_TRAIL_ENABLED` |
| [`Super.Governance.AiBudget`](ai-usage.md#settings) | `SUPER_GOVERNANCE_AI_BUDGET` |
| `Super.Governance.AiCatalog` | `SUPER_GOVERNANCE_AI_CATALOG` |
| `Super.Governance.AiBudgetLimit` | `SUPER_GOVERNANCE_AI_BUDGET_LIMIT` (environment or machine file only) |
| `Super.Governance.AiCatalogOverride` | `SUPER_GOVERNANCE_AI_CATALOG_OVERRIDE` (environment or machine file only) |
| `Super.Governance.AiUsageDirectory` | `SUPER_GOVERNANCE_AI_USAGE_DIRECTORY` (environment or machine file only) |
| [`Super.Siem.Enabled`](security-events.md#settings) | `SUPER_SIEM_ENABLED` |
| [`Super.Siem.Splunk.Token`](splunk.md#the-token) | `SUPER_SIEM_SPLUNK_TOKEN` |
| [`Super.Siem.Sentinel.ClientSecret`](sentinel.md#the-identity) | `SUPER_SIEM_SENTINEL_CLIENT_SECRET` |
| [`Super.Mcp.AllowedServers`](mcp.md#allow-servers-and-tools) | `SUPER_MCP_ALLOWED_SERVERS` |
| [`Super.CodingAgents.MaxAccess`](coding-agents.md#permit-changes) | `SUPER_CODING_AGENTS_MAX_ACCESS` |
| [`Super.Config.FeatureFlags`](feature-flags.md#where-the-flags-come-from) | `SUPER_CONFIG_FEATURE_FLAGS` |

`TRACEPARENT` and `TRACESTATE` are not settings. They hold the
[trace context of the job's caller](trace-context.md#continue-the-callers-trace).

The settings that turn on [security events](security-events.md#settings) or the
[audit trail](audit-trail.md#settings) and choose their destinations accept only the environment and the
machine file. Values from a workflow, an asset or a project have no effect on them. The one exception is the
value of the asset that the operator names for the [Splunk token](splunk.md#the-token)
or a secret for [Microsoft Sentinel](sentinel.md#the-identity).

For [HMAC redaction](redaction-policy.md), supply only an `asset:Name` reference under
the key setting, even in the environment. Bind that name through **Credentials** or
a trusted provider. A literal key prevents the HMAC policy from activating.

When a Robot has no settings reader, Super retains the custom host's redaction policy,
credential reference, activity rules, volume policy, capture level override,
sensitive names and types, and value length.
The host's capture switches, routing and failure thresholds stay host-specific.

The [connection guide](app-insights-connection.md) explains the original 1.0.1
routing key. Existing projects keep working. Treat the destination as sensitive
and prefer an environment variable or an asset reference. A service principal
credential is separate. Use a protected job variable, a credential input or an
asset provider for it. Literal client secrets in Studio, JSON or the plain
Configuration dictionary are ignored. The same rule applies to the API key and the
request headers of the [OpenTelemetry exporter](opentelemetry.md#supply-an-api-key), to the
[Splunk token](splunk.md#the-token) and to the secrets for [Microsoft Sentinel](sentinel.md#the-identity) and the [audit trail](audit-trail.md#settings).

## Supply assets from the workflow

For a project with an `asset:Monitoring` reference, read the approved asset
in the workflow and pass its value under `Monitoring` in the Configuration
dictionary. Pass passwords from Get Credential as `SecureString` values in
the Credentials dictionary. A password for the App Insights service principal
can also be supplied directly under `Super.AppInsights.ClientSecret`. Keep
credential acquisition private in the workflow. When an asset fetch has to
run first, use a parent workflow to load inputs and pass them to an entry point
that begins with Super Initialize, or use a job environment binding.

The resolver looks for the named credential, then a plain input for non-secret
settings, then the host's `IConfigurationAssetProvider`. It reads each provider
asset at most once per execution, including failed reads. The host chooses the
authorized folder and identity. The built-in Orchestrator API client is tracked
in [#130](https://github.com/marius-bughiu/super-activities/issues/130).
There is no automatic Robot-token request in this version.

Super excludes the initializer and its nested argument expressions from argument
capture and fault text. Do not copy secrets into activity names, other argument
values, event properties, workflow logs or persisted workflow variables. A
credential must become a managed string for consumers that require one. Keep it
in scope only for the operation that uses it.

## Set variables in Orchestrator

- In Public Sector, [the October 2026 release](https://docs.uipath.com/orchestrator/automation-cloud/latest/release-notes/public-sector-october-2026)
  documents **Environment Configuration** when creating or editing an RPA process.
  Use Robot 25.10 or later. Select a secret asset in the same folder when available.
  Process environment configuration can travel in a solution export.
- Dedicated supports [job environment configuration for RPA processes](https://docs.uipath.com/orchestrator/automation-cloud/latest/release-notes/dedicated-january-2026).
  Check the deployment's available fields before relying on a job override.
- [Automation Cloud](https://docs.uipath.com/orchestrator/automation-cloud/latest/release-notes/september-2025)
  can return just the key for raw environment variables. A masked response does
  not prove which value a process used. Verify the source in a synthetic run.
- For machine variables, [restart the Robot Service](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/configuration-files)
  after updating the environment. Availability of process-level fields on
  standalone Orchestrator 2026.10 has not been verified.

## Integrate an extension

The experimental interfaces live in Abstractions. A custom host can register one
`IConfigurationAssetProvider` and one `IConfigurationPolicy` as workflow services.
Before Super Initialize, custom host callbacks do not yet have a workflow activity
context. For callbacks that run early or without an initializer, implement these
interfaces on the project's settings reader passed to `UseSuperExtensions`.
The host validates its failure threshold and capture rules before the first
callback. Activities share this resolver and its policy decisions. When a
workflow first supplies Robot services through an activity or Super Initialize,
both callbacks and activities switch to the workflow's resolver. A manual
`AttachToCurrentWorkflow` also validates settings before delivery.
When the host lacks the workflow configuration service, the compatibility
hook shares state through a weak reference to the same live host used for
attachment. Repeated initializers retain the original binding. If a lookup
fails, the active dispatcher pauses until initialization succeeds.
A policy can veto the winning setting. It cannot replace values, enable disabled
extensions or request a lower-priority source. Use trusted providers and keep
lookups bounded. During synchronous activation or dispatch, use the current
resolver. An activity uses `SuperExtensions.ConfigurationForRun(context)` and
calls `SuperExtensions.RegisterConfiguration(metadata)` in CacheMetadata if it
also runs without Super Initialize.

```csharp
#pragma warning disable SUPEREXP001
var resolver = SuperExtensions.CurrentConfiguration;
var service = resolver?.Resolve("Super.Tracing.ServiceName",
    environmentVariable: "OTEL_SERVICE_NAME");
var name = service?.GetValue();
#pragma warning restore SUPEREXP001
```

Set `secret: true` for credentials. Do not log the return value of `GetValue()`.
Super withholds diagnostics containing a resolved credential even after a
configuration retry in the same run. A worker's captured logger stops writing
if its original resolver is collected. Do not rely on exact-value filtering to
recognize a modified or partial credential.
The compatibility reader `SuperExtensions.CurrentSettings` supplies effective
string, Boolean, integer and double values and arrays of those types. For a
non-project override of an array, supply its JSON representation as a string.
The effective reader can differ from the original Studio reader.

## Verify the deployment

Run a synthetic job. The [startup line](diagnostics.md) lists the source kinds used
so far in `sources`. Verbose logging adds per-setting audit lines such as
`configuration Super.AppInsights.Enabled from Environment.` without the selected
value, asset name or path. The global disable switch produces one startup line
with `status=Disabled` and `SUPER-D018`.

Set `SUPER_DIAGNOSTICS=1` in the process environment for extra Verbose detail,
including the capture setting and extension failure threshold. The source and
redaction audit lines remain available without this switch.

For a missing asset, the default [attach policy](../src/Super.Extensions/README.md)
warns and continues without binding. Turn on **Fail the job if Super can't attach**
to throw a catchable `SuperAttachException`. A standalone Track Event skips
delivery on configuration failure. Reload failures leave the resumed workflow
running without a new binding.
