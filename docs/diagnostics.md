# Diagnose a Super run

Use **Get Super Status** to decide whether an extension loaded, whether its circuit
breaker opened and how much telemetry reached a sink. The activity reads local state.
It never starts tracking, retries initialization, connects to a service or flushes a queue.

1. Place **Super Initialize** first in the entry workflow or immediately after
   [Load Configuration](configuration-activities.md) in the same Sequence.
2. Place [Get Super Status](../src/Super.Extensions/Documentation/activities/GetSuperStatus.md)
   after the work you want to inspect. Bind **Status** to a `Super.Extensions.SuperStatus`
   variable. You can also read it in a Catch after an initialization exception.
3. Check `Status.Attach` for null before testing `Status.Attach.State`. Before the
   first initialization attempt there is no attach result. After an attempt the state
   is `Attached`, `Disabled` or `Failed`. A successful retry updates the next snapshot.
4. Check `ConfigurationFailed` separately. A setting lookup can fail **after** a
   successful attach. Correct the binding and explicitly retry initialization.
5. For final delivery counts, check the **Super run summary** in the Robot log.
   A status read during a workflow can precede [activity selection](volume-control.md),
   queue admission and background export.

In an activity, call `SuperExtensions.StatusForRun(context)`. In a synchronous
extension callback, read `SuperExtensions.CurrentStatus`. It returns null outside a
run binding. A snapshot holds public identifiers and counters. It omits configuration
values, exception messages and references to the executor. The attach reason remains
available through the existing `GetAttachStatus` API for troubleshooting. Review
diagnostics before sharing them outside your organization.

The [run summary](run-summary.md) of M.Super.Diagnostics.Activities sends the same counters to your sinks at
the end of a run, together with the activities, exceptions and transactions of the job.

## Check connectivity on demand

Run [Check Super Connections](../src/Super.Extensions/Documentation/activities/CheckSuperConnections.md)
to send HEAD requests through the configured [outbound HTTP profile](outbound-http.md).
Inspect each sink's `Connectivity` for `CheckedAt`, `Stage`, `StatusCode` and
`Reachable`. Get Super Status reads that result without contacting the destination.
Null means no result is available for this binding. An HTTP response confirms
the route only. Verify authorization and delivery with the destination.

## Reading the log

Super writes one startup line for the first initialization attempt, even if it fails.
A successful entry starts with `[SuperExtensions] Super attached on` and includes
the workflow engine, .NET, OS and Super versions, the attach path, the binding phase,
status, sink labels, configuration source kinds, public redaction policy ID and
extension inventory. With a [signed policy](signed-policy.md) it also has the policy's ID, version and hash, or what is
wrong with it. The inventory includes assembly versions and SHA-256 digests
when available. A later initialization can report recovery without duplicating
startup. A disabled run reports the switch once and skips tracking. A reload has
new services, its own counters and a new startup with `binding=reload`. A workflow that
[attached without Super Initialize](workflow-attachment.md#attach-without-super-initialize) has
`binding=automatic`. One that did not attach writes nothing.
If a workflow stores a status variable across a persistence point, that snapshot
describes the earlier activation. Run **Get Super Status** again after resume to
inspect the new binding.

The summary reports each sink's totals after the dispatcher releases selected
activities, runs requested flushes and disposes owned extensions. A successful unload
ends that activation. A failed store write leaves the same dispatcher active.
A drain deadline can leave work pending. A process kill can prevent the summary.

| Field | How to use it |
| --- | --- |
| `Extensions`, `DisabledExtensions` | Compare loaded implementation types with those stopped by the circuit breaker. |
| `ExtensionErrors`, `DispatcherErrors` | Count callback and dispatcher failures even after warning suppression. |
| `UnmappedActivities` | Count unmatched state records. Tracking a subtree deliberately omits records outside it. |
| `ConfigurationSources`, `RedactionPolicyId` | Verify where resolved settings came from and which public policy is active. These fields contain no setting values. |
| `Volume` | Check filtered, sampled, selected, discarded, overflow and limit counts once per activity across destinations. |
| `Sinks` | Read each destination's accepted, exported, dropped, failed and pending event counts. `Truncated` counts names, keys and values that arrived [shortened](app-insights-transactions.md#long-names-and-values). |

A selected activity can contribute an event to more than one sink. Explicit business
events also contribute to sink totals. `Dropped` covers rejection before admission.
`Pending = Accepted - Exported - Failed`. A batch that exhausts retries counts each
event in that batch as failed. A successful exporter return does not confirm downstream
ingestion. Check [delivery behavior](sink-delivery.md) and the destination separately.

Use a short public label such as `Orders` for `SinkOptions.DiagnosticName`. It must
start with an ASCII letter and contain at most 64 ASCII letters, digits, dots,
underscores and hyphens. The default comes from the sink type. Equal labels share
counters within a run. A host-supplied extension with a prebuilt pipeline can
implement `ISinkExtension` and return the same label from `SinkName` for startup.
Return null while inactive. Other pipelines appear when created during activation
or on their first submission. Keep labels free of customer, job and endpoint data.

## Verbose diagnostics and fallback

Set the **Super-specific** process variable `SUPER_DIAGNOSTICS=1` before starting
the executor. Only the exact value `1` enables the extra debug line. It includes
the binding phase, argument capture switch and failure threshold. Remove the variable
after diagnosis. Follow [UiPath's environment guidance](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/environment-variables)
when changing machine variables. Restart the Robot Service to pick up such changes.
[Robot log levels](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels)
can filter verbose output independently. The switch leaves capture, sampling,
configuration source notices and redaction counts unchanged.

When the executor logger is absent, unavailable or throws, listen to the
`M.Super.Extensions` [EventSource](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/eventsource-instrumentation)
in the job process. The payload contains the diagnostic code, safe text and severity.
Event IDs 1–5 represent Critical, Error, Warning, Information and Verbose. Startup
and summary use a reduced set of runtime fields and counts. Other events carry
a code or fixed guidance. Arbitrary activity messages and exception text stay out of
this process-wide channel. Use the diagnostic code for alert matching.

## Stable diagnostic codes

Keep published numbers assigned to their original meaning. Use the text for details.
Counters continue after warnings stop. The final summary has its own line.

- The shared warning limit is three reports per code per activation across all
  initialization attempts. A failed startup consumes one report for its own code.
  Some sources report once. A sender created outside a run limits its own captured
  logger to three coded reports.
- Two events are logged each time without this limit. They are an exception from Inject Fault (`SUPER-D025`) and a golden file
  that Verify Snapshot wrote (`SUPER-D024`).
- The [feature flag activities](feature-flags.md#read-the-result) write each different result once (`SUPER-D060` to `SUPER-D062`)
  and stop after 200 results in a workflow.
- The dispatcher uses **Extension failure threshold** (default 10) for two separate
  limits. It logs callback failures (`SUPER-D005`) per extension and internal
  dispatcher errors (`SUPER-D007`) per dispatcher. With the default threshold,
  12 internal errors produce 10 warnings and a `DispatcherErrors` count of 12.
  A failing capability getter during initialization uses the shared limit above.
- Consecutive failures of the same callback can also disable the extension.
  The circuit breaker emits a separate `SUPER-D006` notice when it trips.
  Dispatcher errors alone do not disable extensions.

| Code | Meaning | Action |
| --- | --- | --- |
| `SUPER-D001` | Attached through the provider or host, or recovered on retry | Confirm the loaded types and active policy. |
| `SUPER-D002` | Used the reflection compatibility path | Verify the provider on this Robot build and keep the runtime fingerprint. |
| `SUPER-D003` | Attachment failed | Check the named step, runtime support and [attachment guide](workflow-attachment.md). |
| `SUPER-D004` | Configuration resolution failed | Check asset availability, source policy, machine settings and redaction credentials. Retry explicitly. |
| `SUPER-D005` | An extension callback or capability getter failed, including an invalid [scope decision](super-scope.md) | Locate the extension and method. Reproduce with synthetic inputs. |
| `SUPER-D006` | The circuit breaker disabled an extension | Correct repeated callback failures before starting another run. |
| `SUPER-D007` | Dispatcher failure | Check the reported stage, definition mapping, capture or drain callback. |
| `SUPER-D008` | A destination rejected events | Compare drops with queue capacity, shutdown order and redaction settings. For an [AI record](ai-audit-records.md#choose-a-destination), check that a destination is turned on and that the event log and standard output have `AllEvents`. |
| `SUPER-D009` | A sink failed to deliver events, or Application Insights or OpenTelemetry reported a delivery problem | Check endpoint health, authorization, retries and drain timeout. |
| `SUPER-D010` | Tracking coverage, event subscriptions or timing was incomplete | Move initialization first and check the tracked root, profile and active instance count. |
| `SUPER-D011` | Activity selection hit limits, fallback or a configuration change | Inspect volume counters before changing limits. |
| `SUPER-D012` | A value could not be formatted safely or capture exclusions could not be loaded | Check supported argument types and project settings access. |
| `SUPER-D013` | Activity, volume or extension selection settings are invalid, the [capture level override](capture-level.md#when-the-override-cannot-be-read) cannot be read, or a source other than Project Settings tried to turn on a test setting | Validate the JSON, the allow-list and the level in both execution modes. |
| `SUPER-D014` | Extension discovery, registration or cleanup issue, or an extension that cannot use one of its settings or destinations | Read the message. For a missing extension, verify direct dependencies, declarations, unique names and disposal. For security events, compare the [settings](security-events.md#settings) and check whether the [event log is registered](event-log.md#if-the-log-is-not-registered). |
| `SUPER-D015` | An extension requested arguments after the tracking profile was fixed | Enable capture in the original host registration if appropriate. |
| `SUPER-D016` | Run summary without a reported sink failure or rejection | Check pending work, selection counts and disabled extensions. |
| `SUPER-D017` | Extra diagnostic detail is enabled | Remove the environment switch after troubleshooting. |
| `SUPER-D018` | Tracking disabled by operations | Confirm the intended `SUPER_DISABLED` setting and source. |
| `SUPER-D019` | Sink cleanup failed or timed out | Verify cancellation, shutdown order and the drain deadline. |
| `SUPER-D020` | Application Insights activation or explicit event configuration issue, or a diagnostics library that cannot carry [requests and dependencies](app-insights-transactions.md#limits) | Check the connection, authentication mode, enabled setting, `OTEL_SDK_DISABLED` and event name. |
| `SUPER-D021` | OpenTelemetry activation or setting issue | Correct the [setting](opentelemetry.md#if-no-trace-arrives) that the message names. |
| `SUPER-D022` | Trace context missing, malformed or not recorded by the caller | See [If the parts are not connected](trace-context.md#if-the-parts-are-not-connected). |
| `SUPER-D023` | The [test profile](testing-activities.md#turn-on-the-test-profile) is on, so Inject Fault can fail the run | Expected in a test. In production, turn off the project setting and publish again. |
| `SUPER-D024` | Verify Snapshot wrote a golden file or refused to | Review the file and turn off [Update snapshots](testing-activities.md#compare-with-a-snapshot). |
| `SUPER-D025` | Inject Fault threw an exception on purpose | Expected in a test. See `SUPER-D023`. |
| `SUPER-D026` | An activity for [custom spans](custom-spans.md) ran without a destination for spans, or a span reached its limit of attributes or events | Check the exporter or the connection. Add fewer attributes and events to one span. |
| `SUPER-D046` | The [metrics](metrics.md#limits-and-costs) of a run reached a limit. Further series are combined. | Use attributes with fewer different values, list the queue names or raise **Metric series limit**. |
| `SUPER-D047` | A metric of the workflow was ignored, because no destination takes metrics or its name, unit or value is wrong | Check the [exporter](metrics.md#settings), or [the name and the value](metrics.md#record-your-own-values). |
| `SUPER-D057` | A run wrote more [log messages](logs.md#which-messages-leave) than the volume policy allows. The others do not leave. | Raise **Minimum log level**, or `perJob` and `perMinute` in the [volume policy](volume-control.md). The Robot log has all messages. |
| `SUPER-D040` | Forward Orchestrator Events found no destination that confirms events, or a destination did not confirm them | Check the destinations. The checkpoint stays, so the [next run repeats the events](orchestrator-events.md#if-events-are-missing). |
| `SUPER-D041` | Another job changed the same checkpoint, or the checkpoint is later than the time of Orchestrator | Allow [one job at a time](orchestrator-events.md#limits-of-the-checkpoint) for each checkpoint asset. For a later time, check the clock of the server and who changed the asset. |
| `SUPER-D042` | The overlap holds more events than a checkpoint remembers | Use a shorter overlap. The next run sends some events again. |
| `SUPER-D027` | A [local MCP server](mcp.md#read-the-errors-of-a-server) did not get ready | Read the end of its error output in the message. Check the command, its version and the variables that it needs. |
| `SUPER-D028` | An MCP server describes tools that a client must leave out | Ask the operator of the server to correct the `x-mcp-header` entries of these tools. Call MCP Tool does not run them. The other tools work. |
| `SUPER-D029` | The audit trail is off because of a setting, a key or the network configuration, or it ignores an invalid activity map | Compare the [settings](audit-trail.md#settings). The message never repeats the value. |
| `SUPER-D030` | The audit trail lost records, has no timestamp or could not sign or send every checkpoint yet | See [Behavior when something fails](audit-trail.md#behavior-when-something-fails) and check the key, the storage and the free disk space. |
| `SUPER-D031` | Names or values were too long for Application Insights and arrived shortened, in a workflow without Super Initialize | Look for the [`.length` dimensions](app-insights-transactions.md#long-names-and-values). Send shorter values or raise the limit on values. |
| `SUPER-D032` | A budget for AI calls is used up | Read which [budget](ai-usage.md#when-a-budget-is-used-up) it is. Change it, or handle `AiBudgetExceededException` in the workflow. |
| `SUPER-D060` | The source of the [feature flags](feature-flags.md#where-the-flags-come-from) is missing or broken, so the activities use their default values | Check `Super.Config.FeatureFlags` or the input **Flags**. The message names the reason. |
| `SUPER-D061` | A [feature flag](feature-flags.md#read-the-result) is missing or cannot be used, so the activity uses its default value | Compare the flag with the [supported format](feature-flags.md#format-of-the-definitions) and with **Value type**. |
| `SUPER-D062` | The variant, the reason and the source of a [feature flag](feature-flags.md#read-the-result) | None. This is information. |
| `SUPER-D033` | An AI budget or a list of AI activities cannot be read | Compare the [settings](ai-usage.md#settings) with their schema. Until then the budget counts as used up. |
| `SUPER-D034` | The AI total of a process may be too low, or cannot be read and counts as used up | Check the [folder](ai-usage.md#budgets-of-a-process) of the totals and delete a damaged file. The budget of the job still works. |
| `SUPER-D036` | The operator's [signed policy](signed-policy.md) was rejected or could not be read | Look up the [reason](signed-policy.md#reasons) in the message. The line also says what applies now. |
| `SUPER-D037` | A part of the policy does not apply to this run, Super could not attach, or `SUPER_DISABLED` turned the policy off | Look up the [gap](signed-policy.md#gaps). Remove the switch when the emergency is over. |
| `SUPER-D038` | The policy overrides a setting. An information, once for each key. | Remove the setting from the project if the policy is right. |
| `SUPER-D058` | The audit trail is off or did not take [evidence](audit-evidence.md), or a value has no hash | Turn on the trail, check the free disk space and [set the key](audit-evidence.md#keyed-hashes) of the redaction policy. |
| `SUPER-D059` | An attached file is not in every store yet | The copy waits for [the next run](audit-evidence.md#when-something-fails). Check the storage, the time limit and whether another program has the file open. |
| `SUPER-D053` | A text of the workflow contained a [secret value](secret-masking.md) that the workflow had read. Super masked it. | Look at the named argument. The logs of UiPath and the called service can still have the value. Change the secret if it reached them. |
| `SUPER-D054` | A workflow read more than 256 secret values, so Super [no longer masks](secret-masking.md#limits) the ones that it has not read for the longest time | Read each credential once, before a loop. |
| `SUPER-D055` | `Super.Siem.ActivityMap` is not valid or cannot be read, so Super does not [mask the secrets](secret-masking.md#what-counts-as-a-secret) of activities that only this map names | Correct the JSON object, or check the asset that holds it. One wrong entry makes the whole map invalid. |
