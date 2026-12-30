![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# Super Activities for UiPath

Use **Super Initialize** to observe the activities of a UiPath workflow. In this source revision, the Application
Insights extension sends each job as [one transaction](docs/app-insights-transactions.md): a request
for the job, a dependency for each selected activity and an exception for each fault. The [OpenTelemetry extension](docs/opentelemetry.md) sends each job
as one trace to a collector. Argument capture is off by default.

**Installing from NuGet?** Start with [your first App Insights workflow on 1.0.1](docs/getting-started.md).
Check loading without Azure. If you connect a test resource, look for an `Activity` event.
For packages built from this repository, use the [source quick start](#quick-start).

[Choose an offline Studio sample](samples/README.md#choose-an-offline-sample) to make an HTML report
or validate orders without a service account. These examples use packages built from source.

## Packages

On nuget.org, check both the exact package ID and the owner
[`marius.bughiu`](https://www.nuget.org/profiles/marius.bughiu) before installing.
The [`M.Super.*` naming convention](https://github.com/marius-bughiu/super-activities/blob/main/docs/package-identity.md)
alone cannot establish who published a package.

### NuGet 1.0.1

| Package | What you get in Studio | Before upgrading |
| --- | --- | --- |
| [M.Super.AppInsights.Activities](https://www.nuget.org/packages/M.Super.AppInsights.Activities/1.0.1) | **App Insights** in Project Settings. NuGet also installs M.Super.Extensions. | [Keep existing event queries working](docs/app-insights-transactions.md#move-from-the-events-of-version-1) |
| [M.Super.Extensions](https://www.nuget.org/packages/M.Super.Extensions/1.0.1) | **Super Initialize** connects installed extensions to your workflow. | [Upgrade Extensions and App Insights together](docs/package-identity.md#upgrading-existing-projects) |
| [M.Super.Activities](https://www.nuget.org/packages/M.Super.Activities/1.0.1) | This package contains only the **Write Message** sample. Retry With Backoff and Poll Until require a development build. | [Replace Write Message while 1.0.1 is still installed](docs/activities-charter.md#migrating-from-101) |

### Packages built from source

Development builds of packages with activities include Markdown reference pages under `content/docs/`.
After package restore, [Studio Desktop 2025.10.16](https://docs.uipath.com/studio/standalone/2025.10/release-notes/2025-10-16)
and [2026.10](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects)
document a local copy at `.local/docs/packages/<PackageId>/overview.md`. Follow its links
to the settings, activity examples and, for App Insights, queries and troubleshooting.
Published 1.0.1 packages predate these pages.
Read the [versioning and deprecation policy](docs/versioning.md) before upgrading.
Each package includes its own changelog, XML reference and dependency notices.
Matching portable symbols are built separately for Source Link debugging.

| Package | Contents | Verification |
| --- | --- | --- |
| **M.Super.AppInsights.Activities** | One [request per job](docs/app-insights-transactions.md) with its activities and faults, and the **Track Event** activity for named events. A [template](docs/app-insights-workbook.md) adds a workbook, queries and alert rules. | [TransactionTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/TransactionTests.cs) and [AppInsightsExtensionTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/AppInsightsExtensionTests.cs) |
| **M.Super.Extensions** | **Super Initialize**, [Super Scope](docs/super-scope.md), [Get Super Status](src/Super.Extensions/Documentation/activities/GetSuperStatus.md), [steps in coded workflows](docs/coded-workflows.md), [trace context](docs/trace-context.md) for jobs, HTTP calls and queue items, extension registration, tracking, Workflow Analyzer rules and [one signed policy for all robots](docs/signed-policy.md) | [ProjectDiscoveryTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/ProjectDiscoveryTests.cs) and [CLI results](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md) |
| **M.Super.Extensions.Abstractions** (unreleased) | [Batch sinks and experimental observers](docs/extension-contracts.md) for .NET 6 without UiPath or designer dependencies | [Run the standalone sample](samples/completion-observer) and [API baseline](src/Super.Extensions.Abstractions/PublicAPI.Unshipped.txt) |
| **M.Super.Extensions.Core** (unreleased) | [Orchestrator API client](docs/orchestrator.md) and shared HTTP transport for .NET applications without a workflow engine | [Core tests](tests/Super.Extensions.Core.Tests) and [design decision](docs/orchestrator-client.md) |
| **M.Super.Activities** | [Retry With Backoff](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/RetryWithBackoff.md) repeats a failing step and [Poll Until](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/PollUntil.md) waits for a value. [Validate Arguments](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/ValidateArguments.md) and [Validate Data Table](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/ValidateDataTable.md) report every problem in the input at once. [Render Template](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/Documentation/activities/RenderTemplate.md) builds text and HTML from data. All of them work without Super Initialize. [Replace the 1.0.1 Write Message sample before upgrading](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Activities/README.md) | [Workflow tests](https://github.com/marius-bughiu/super-activities/tree/main/tests/Super.Activities.Tests) and Robot checks for [retries](https://github.com/marius-bughiu/super-activities/tree/main/tools/robot-checks/retry), [polling](https://github.com/marius-bughiu/super-activities/tree/main/tools/robot-checks/poll), [validation](https://github.com/marius-bughiu/super-activities/tree/main/tools/robot-checks/validate) and [templates](https://github.com/marius-bughiu/super-activities/tree/main/tools/robot-checks/template) |
| **M.Super.Audit.Activities** (unreleased) | [Get Job Provenance](docs/job-provenance.md) reports package and assembly identities per workflow activation and compares them with an optional SBOM. [Write AI Audit Record](docs/ai-audit-records.md) keeps one record of each AI call, by default without the text of its prompt or answer. A signed [audit trail](docs/audit-trail.md) shows whether somebody changed or removed a record. **Seal Evidence** and **Attach Evidence File** add the [evidence of a control](docs/audit-evidence.md). | [Audit tests](tests/Super.Audit.Activities.Tests) |
| **M.Super.Banking.Activities** (unreleased) | [Read bank statements](docs/bank-files.md) in camt.052, camt.053, camt.054, MT940 and BAI2 into the same tables, create SEPA credit transfer files (pain.001) and read the answer of the bank (pain.002). Totals and balances are checked. It works without Super Initialize. | [Bank file tests](tests/Super.Banking.Activities.Tests) and [sample](samples/bank-statement) |
| **M.Super.Calendar.Activities** (unreleased) | [Business days, business hours, SLA deadlines](docs/business-calendar.md) and the next cron time. One calendar combines the time zone, the business hours and holidays from iCalendar or CSV files, tables and Orchestrator calendars. It works without Super Initialize. | [Calendar tests](tests/Super.Calendar.Activities.Tests) and [sample](samples/sla-deadline) |
| **M.Super.CodingAgents.Activities** (unreleased) | [Give a prompt to Claude Code or Codex](docs/coding-agents.md) and get the text, a structured answer, the tokens and the session. The agent can only read files by default and gets only the variables of the robot that programs need to start. | [Workflow tests](tests/Super.CodingAgents.Activities.Tests) with a stand-in and a [sample](samples/coding-agents/README.md) |
| **M.Super.Config.Activities** (unreleased) | [Typed configuration](docs/configuration-activities.md) loads JSON, YAML or `Config.xlsx` and checks settings, assets and queues. [Feature flags](docs/feature-flags.md) turn steps on or off without a new version. | [Configuration tests](tests/Super.Config.Activities.Tests) |
| **M.Super.Coordination.Activities** (unreleased) | [Locks between robots](docs/coordination.md) on SQL Server, PostgreSQL, Redis or Azure Blob Storage: Lock Scope, Semaphore Scope, Ensure Single Instance, Acquire Lock and Release Lock. [Run Once](docs/run-once.md), Was Step Done, Mark Step Done and Clear Idempotency Key keep a retried job from repeating a side effect. [Rate Limit Scope and Circuit Breaker Scope](docs/resilience.md), Get Circuit State and Reset Circuit protect a system that many robots call. They work without Super Initialize. | [Coordination tests](tests/Super.Coordination.Activities.Tests) |
| **M.Super.Diagnostics.Activities** (unreleased) | Keep recent transitions in a [flight recorder](docs/flight-recorder.md) or save a [failure snapshot](docs/failure-snapshot.md) with the activity path and filtered causes. Get a [summary of each run](docs/run-summary.md) with exact counts. Change the [capture level](docs/capture-level.md) per process or for a part of a workflow. | [Diagnostics tests](tests/Super.Diagnostics.Activities.Tests) |
| **M.Super.Governance.Activities** (unreleased) | [Workflow Analyzer rules](docs/security-rules.md) find hardcoded credentials, insecure transport, unsafe SQL and commands, credentials in logs, unapproved feeds, prerelease packages and risky use of AI steps, coding agents and MCP servers. [AI usage and budgets](docs/ai-usage.md) count the AI calls of each job, estimate their units and stop Super's own calls when a budget is used up. | [Rule tests](tests/Super.Governance.Activities.Tests) and [UiPath CLI checks](docs/robot-compatibility.md#security-rules-in-studio) |
| **M.Super.Data.Activities** (unreleased) | [Parquet, Avro and YAML files](docs/data-files.md) keep their column types, large files are read in batches and CSV converts to and from Parquet. No native libraries. It works without Super Initialize. | [Data file tests](tests/Super.Data.Activities.Tests) and [sample](samples/data-files) |
| **M.Super.DataProtection.Activities** (unreleased) | [Protect personal data](docs/data-protection.md) offline: Redact Text, Mask Value, Tokenize Value, Detokenize Value and Hash for Join. They work without Super Initialize. | [Data protection tests](tests/Super.DataProtection.Activities.Tests) and [reversible tokens](docs/token-format.md) |
| **M.Super.Edi.Activities** (unreleased) | [X12 and EDIFACT files](docs/edi.md) become JSON or tables with the names of your own map, and back. Seven activities check envelopes, build and split interchanges and write 997, 999 and CONTRL. The package has no dictionaries of the standards. It works without Super Initialize. | [EDI tests](tests/Super.Edi.Activities.Tests) |
| **M.Super.Guardrails.Activities** (unreleased) | [Offline guardrails](docs/guardrails.md) screen prompts, wrap untrusted text, check output policy and sanitize markup. | [Guardrails tests](tests/Super.Guardrails.Activities.Tests) |
| **M.Super.Http.Activities** (unreleased) | [Acquire and cache OAuth 2.0 tokens](docs/oauth.md), [send GraphQL requests and collect pages](docs/graphql.md), [create and validate JSON Web Tokens, sign AWS requests and verify webhooks](docs/signing.md). | [HTTP tests](tests/Super.Http.Activities.Tests) |
| **M.Super.Json.Activities** (unreleased) | [Query, change and compare JSON](docs/json-activities.md), process large JSON Lines files in batches and check documents with [Validate JSON Schema](src/Super.Json.Activities/Documentation/activities/ValidateJsonSchema.md). It works without Super Initialize. | [Workflow tests](tests/Super.Json.Activities.Tests) and [UiPath CLI checks](docs/robot-compatibility.md) |
| **M.Super.Mcp.Activities** (unreleased) | [Use tools, resources and prompts](docs/mcp.md) of Model Context Protocol servers that your project allows, on this machine or over HTTP. It needs no Integration Service. | [Workflow tests](tests/Super.Mcp.Activities.Tests) and a [sample](samples/mcp-client/README.md) |
| **M.Super.Messaging.Activities** (unreleased) | [Publish, receive and settle messages](docs/messaging.md) with the same activities for every broker. It comes with the package for your broker. | [Messaging tests](tests/Super.Messaging.Activities.Tests) |
| **M.Super.Messaging.Kafka.Activities** (unreleased) | **Kafka Connection** commits offsets only up to the first open message. It needs a [native library](docs/kafka-client.md). | [Kafka tests](tests/Super.Messaging.Kafka.Activities.Tests) |
| **M.Super.Messaging.RabbitMQ.Activities** (unreleased) | **RabbitMQ Connection** waits for publisher confirms and stores a reason with dead letters. | [RabbitMQ tests](tests/Super.Messaging.RabbitMQ.Activities.Tests) |
| **M.Super.Messaging.ServiceBus.Activities** (unreleased) | **Service Bus Connection** renews message locks during long work. It connects with a shared access policy. | [Service Bus tests](tests/Super.Messaging.ServiceBus.Activities.Tests) |
| **M.Super.OpenTelemetry.Activities** (unreleased) | [OpenTelemetry traces](docs/opentelemetry.md) send each job to an OTLP/HTTP collector with a span per activity. [Presets](docs/opentelemetry-backends.md) cover common backends. [Start Span, Add Span Attributes, Add Span Event and Record Exception](docs/custom-spans.md) add your own spans and values, also for Application Insights. [Metrics](docs/metrics.md) cover activities, jobs, queue transactions and your own numbers. [Log messages](docs/logs.md) can join the trace. | [Trace tests](tests/Super.OpenTelemetry.Activities.Tests) |
| **M.Super.SecOps.Activities** (unreleased) | [Offline IOC toolkit](docs/ioc-toolkit.md) extracts, defangs, refangs, normalizes and matches indicators of compromise and exchanges them as STIX 2.1. [Certificate activities](docs/certificates.md) find server and Windows certificates that end soon. It works without Super Initialize. | [Corpus and schema tests](tests/Super.SecOps.Activities.Tests) |
| **M.Super.Siem.Activities** (unreleased) | The [Security Event Forwarder](docs/security-events.md) records credential reads, web requests, mail, file changes and other actions as JSON lines for a SIEM. The [Windows event log](docs/event-log.md) links the alerts of an endpoint product to the job. The events can also go to [Splunk](docs/splunk.md), [Microsoft Sentinel](docs/sentinel.md) and a [syslog receiver](docs/syslog.md) with CEF or LEEF. [Forward Orchestrator Events](docs/orchestrator-events.md) adds the audit and job events of Orchestrator. **Send Security Event** adds business events. | [Security event tests](tests/Super.Siem.Activities.Tests), [record format](docs/telemetry/security/1.2.0.md) and [collector samples](samples/event-log) |
| **M.Super.Testing.Activities** (unreleased) | [Test helpers](docs/testing-activities.md) compare tables by key and text or JSON with a snapshot, inject faults in test runs only and check which steps ran. | [Testing tests](tests/Super.Testing.Activities.Tests) |
| **M.Super.Cli** (unreleased) | [`super verify` and `super inject`](docs/cli.md) check and add Super Initialize. [`super jobs`](docs/orchestrator.md) lists jobs. [`super sbom`](docs/project-sbom.md) inventories packages and DLLs. [`super deps audit`](docs/dependency-audit.md) checks them against advisories and a policy. [`super policy`](docs/signed-policy.md) signs and tests a policy for all robots. [`super deps agent-docs`](docs/agent-docs.md) checks what packages and skills tell coding agents. [`super sarif`](docs/sarif.md) exports analyzer findings. [`super guard`](docs/agent-guard.md) checks the `uip` commands of coding agents. [`super diff`](docs/diff.md) compares workflows without layout changes, and [`super digest`](docs/digest.md) outlines them. [`super access`](docs/access-report.md) reports used systems and unused access. [`super trace` and `super mcp`](docs/trace-command.md) show a person or a coding agent where a job failed. [`super provenance check`](docs/provenance.md) requires a review of each file from a coding agent. See the [guardrail kit](samples/agent-guardrails/README.md) and the [hardening guide](docs/agent-hardening.md). [`super scan`](docs/scan.md) lists the processes of an estate with their versions, hosts and hardcoded secrets. | [CLI tests](tests/Super.Cli.Tests), [SBOM](.github/actions/super-sbom), [SARIF](.github/actions/super-sarif) and [pull request](.github/actions/super-diff) integrations |

For a security review, start with the [security review pack](docs/security/README.md). It lists the connections, data,
local files and permissions of each package. It also has a threat model, a [hardening checklist](docs/security/host-hardening.md)
for Robot machines and a [control mapping](docs/security/control-mapping.md) for SOC 2, ISO/IEC 27001, NIST SP 800-53 and PCI DSS.

## Local Agent Skills

[Review the three skills and project-local installation steps](docs/agent-skills.md).
[Preview adoption](skills/super-adopt/SKILL.md), [plan a sink](skills/super-configure-sink/SKILL.md) or
[diagnose a failure from local snapshots](skills/super-diagnose-job/SKILL.md). Adoption starts with a read-only
inventory even without the unreleased CLI. Project edits require explicit approval.

## Quick start

**No Studio?** With the .NET 10 SDK and a one-time restore, you can
[run the completion observer offline](samples/completion-observer).
The sample checks that its callback receives exactly one `Completed` event.

These instructions describe this source revision. For published packages, follow the
[1.0.1 guide](docs/getting-started.md). Review the [registration changes](#how-super-finds-extensions)
before upgrading.

1. Enable the **Official** source in Studio and install **M.Super.AppInsights.Activities**
   from your NuGet feed. NuGet restores **M.Super.Extensions** automatically. For builds
   from this revision, include **M.Super.Extensions.Core** and **M.Super.Extensions.Abstractions**
   in the feed for automatic restore.
   Published 1.0.1 builds require *Include Prerelease* for their designer dependency.
2. For automatic monitoring, place **Super Initialize** first in every XAML entry point, including test cases.
   If using [Load Configuration](docs/configuration-activities.md), place that
   one activity immediately before Super Initialize in the same Sequence.
   In a Flowchart, use the start step. In a State Machine, put it first in the initial state's Entry.
   Under **Additional events** select **Activity hierarchy** and **Activity faults** for exact nesting
   and exceptions.
   For named events alone, follow [Track Event without automatic monitoring](#track-event-without-automatic-monitoring).
3. In the Azure portal, open **Application Insights → your resource → Overview**. Copy the
   **Connection string** into **Project Settings → App Insights → Connection string** for
   each execution mode. Leave **Capture arguments** off for a first run.
4. Check the Robot startup line for `status=Attached` and `AppInsights` in `sinks`.
   The [diagnostics guide](docs/diagnostics.md) explains missing sinks and warning codes.
   Run this query in Application Insights Logs. Each row is a job.

   ```kusto
   requests
   | project timestamp, job = name, success, outcome = resultCode, duration, operation_Id
   | order by timestamp desc
   ```

   Open a job under **Performance** or **Failures** to see its activities as a tree.
   The [transaction guide](docs/app-insights-transactions.md) explains the fields and more queries.

On a short, successful run, look for the root and up to ten of the slowest other activities.
The [default volume policy](docs/volume-control.md) excludes nested `Sequence` completions
and keeps all eligible activities on a fault or a run lasting at least 30 seconds, within limits.
To send all eligible activities immediately, including nested sequences, set
**Project Settings → Super Extensions → Volume policy** to `{"successPercent":100,"exclude":[]}`.
Activity rules, rate limits and best-effort delivery still apply.

### Queries on legacy events

Version 1 sent one custom event per activity. **Those events are now off by default.** If your queries,
alerts or workbooks read them, set `SUPER_APPINSIGHTS_LEGACY_EVENTS=true` before you deploy, or upgrade in
Studio and set **Project Settings → App Insights → Legacy events** to true before you publish. The jobs then
send both forms, which costs more. Version 3 will remove the setting. An upgraded Super Initialize also needs
the two **Additional events** of the quick start, or it sends no exceptions and logs a `SUPER-D010` warning.
Follow the [migration](docs/app-insights-transactions.md#move-from-the-events-of-version-1).

With **Legacy events** on, this query returns one row per activity. It uses the default event name.

```kusto
customEvents
| where name == "Activity"
| project timestamp,
          workflow = tostring(customDimensions.WorkflowInstanceId),
          activity = tostring(customDimensions.ActivityName),
          state = tostring(customDimensions.State)
| order by timestamp desc
```

The queries on `customEvents` in this README use the default legacy dimensions. For the
[versioned names and query](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/1.2.0.md),
enable **Use versioned dimensions** in App Insights settings or set
`AppInsightsSettings.UseVersionedDimensions` to `true`. This includes the executor job GUID
when available. In either mode, Track Event moves caller keys starting with `uipath.` or
`io.github.marius_bughiu.super.` under `io.github.marius_bughiu.super.property.`.

### Activity duration

A dependency has its duration in `duration`. It includes waits. A container includes its children,
so adding their times together would count some work twice.

To find the slowest activity types by [95th percentile](https://learn.microsoft.com/en-us/kusto/query/percentiles-aggregation-function),
run this query in Application Insights Logs. It includes all three outcomes.
The default policy favors slower activities, so the percentile can overstate typical durations.

```kusto
dependencies
| where type == "InProc"
| extend activityType = tostring(customDimensions["io.github.marius_bughiu.super.activity.clr_type"])
| where isnotempty(activityType)
| summarize samples = count(), p95Ms = percentile(duration, 95) by activityType
| order by p95Ms desc
```

For [legacy events](#queries-on-legacy-events), `timestamp` is the UTC time CoreWF recorded Closed,
Faulted or Canceled. `customDimensions.DurationMs` measures the time since Executing for the same activity
instance. Replace `Activity` if you changed the event name. The query counts only events with a measured
duration.

```kusto
customEvents
| where name == "Activity"
| extend activityType = tostring(customDimensions.ActivityType),
         elapsedMs = todouble(customDimensions.DurationMs)
| where isnotempty(activityType) and isnotnull(elapsedMs)
| summarize samples = count(), p95Ms = percentile(elapsedMs, 95) by activityType
| order by p95Ms desc
```

Zero means the two records had the same timestamp. The dimension is absent if a start
was missed, the workflow reloaded on another dispatcher, or the clock went backwards.
See [timing limits and ordering](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-events.md#timing-and-order).

### Track Event without automatic monitoring

Configure the connection as above. Add **Track Event** to your workflow and set **Event Name**
to a nonempty string such as `OrderPlaced`. In **Event Properties**, add a row with key
`ItemCount` and an integer expression. A blank name at runtime logs an error and skips the event.
An inactive sender warns the Robot once per workflow.

**SUPER-001** still requires initialization for automatic monitoring and defaults to Error.
If the whole project intentionally uses only explicit events and your policy allows it, set
SUPER-001 to Warning in [Workflow Analyzer](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-workflow-analyzer).
Otherwise keep Super Initialize first. Track Event works in both cases and produces no extra
automatic completion event for itself. Its named event bypasses automatic sampling and can
arrive before earlier activity completions.

```kusto
customEvents
| where name == "OrderPlaced"
| project timestamp, items = toint(customDimensions.ItemCount),
          workflow = tostring(customDimensions.WorkflowInstanceId), operation_Id
```

The workflow ID is always present. After Super Initialize the event also has the operation of the job, so it
appears in the job's transaction.
Without an App Insights extension, **each call** waits up to the configured flush timeout.
See [sender lifetime and property rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-connection.md#track-event).

### Configure each environment

[Choose a source per setting](docs/configuration.md) without republishing the workflow.
The [REFramework sample](samples/reframework-config/README.md) shows how to
replace a workbook dictionary with typed outputs and check values at startup.
Set `SUPER_DISABLED=true` to skip tracking, or use `SUPER_DISABLED_EXTENSIONS` for
a list of full extension type names. Super logs the source of each selected setting.

### Check a running workflow

Place **Get Super Status** after **Super Initialize** and bind **Status** to a
`Super.Extensions.SuperStatus` variable. Check `Attach` before reading `Attach.State`.
It is null before the first initialization attempt. The snapshot includes loaded
extensions, any disabled by the circuit breaker, and delivery counts for each sink.
Read again to see updated counts. The activity leaves tracking and delivery unchanged.

For an on-demand network check, run **Check Super Connections**. Inspect
`Connectivity` on each registered sink for the time, stage and HTTP status.
Configure [outbound HTTP](docs/outbound-http.md) for a proxy, private certificate
authority, mutual TLS or custom timeouts.

At run completion, look for `Super run summary` in the Robot log. Its code is
`SUPER-D009` for failed batches, `SUPER-D008` for drops without failures or
`SUPER-D016` otherwise. A nonzero `pending` count means the worker still had events
queued or in flight. To investigate, set `SUPER_DIAGNOSTICS=1` in the job environment
and enable Verbose logging for a test run.

### Connection settings

The **Instrumentation Key** field from 1.0.1 is now called **Connection string**. Existing
projects keep their saved debug and runtime values. A bare instrumentation key still works
with a warning about the legacy global endpoint. Use the full string from the resource
to select its regional endpoint. An empty or invalid setting leaves App Insights dormant.

See the [connection guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-connection.md)
for validation, firewall destinations, sovereign clouds and Microsoft Entra requirements.
For a resource with local authentication disabled, set **Authentication** to **ManagedIdentity**
or **ServicePrincipal** and grant the identity **Monitoring Metrics Publisher** on the resource.
Supply a service principal secret through a protected job variable, named asset or the
**Credentials** input. The default **ConnectionString**
mode uses local authentication.

This revision uses the Azure Monitor OpenTelemetry exporter. The `customEvents` query above needs **Legacy events**.
An executor that has already loaded DiagnosticSource 6 or 8 may fail to load the exporter.
See the [migration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-connection.md)
and [runtime comparison](https://github.com/marius-bughiu/super-activities/blob/main/docs/app-insights-exporter.md)
before deploying. Live Robot and Azure ingestion checks are pending.

### Studio dependencies

The Studio designers depend on `System.Activities.ViewModels` from the [UiPath Official feed](https://pkgs.uipath.com/official/index.json).
The package lists the [UiPath MSSA](https://www.uipath.com/hubfs/legalspot/UiPath_MSSA.pdf) as its license.
Source builds use stable version `1.20251103.2`. See the [build guide](https://github.com/marius-bughiu/super-activities/blob/main/CLAUDE.md#designer-compatibility) for compatibility checks.

## Limitations and support matrix

| Project or environment | Evidence |
| --- | --- |
| Windows | CLI packaging passed on Windows for .NET 6, 8 and 10. Studio Run, Debug and attended and unattended Robot execution remain unverified. |
| Cross-platform | CLI packaging passed on Linux and macOS for the same targets. Studio, attended and unattended Robots, Linux containers and serverless execution remain unverified. |
| Windows FIPS policy | A [CI job](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#windows-fips-policy) runs the test suites with the policy on. Studio and Robots remain unverified. Super is not FIPS validated. The [cryptography inventory](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/cryptography.md) lists each algorithm. |
| Windows-Legacy | Unsupported. |
| Studio Web | Outside the project targets and untested. |

The [full matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
separates compiler checks from actual Robot runs. The in-process tests use CoreWF on .NET 8 and 10.

- **Tracking callbacks.** Super receives tracking records the runtime delivers for activities it
  can match in the current workflow. `OnActivityStarted` observes an Executing record when the
  runtime delivers it. The body may already have run. The callback cannot veto execution.
  See [CallbackTimingTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/CallbackTimingTests.cs).
- **Workflow boundaries.** The [in-process XAML tests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/Workflows/README.md)
  cover nested definitions and a bookmark. On CoreWF, unloading releases the old exporter.
  A new host keeps the workflow ID and discovers extensions again before the bookmark resumes. The next part
  keeps the trace and is linked to the part before it.
  A workflow with any activity of a package that uses Super Extensions attaches without its own Super Initialize if its caller passes a
  [trace context](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md#start-an-isolated-or-separate-workflow).
  [See how the dispatcher attaches](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md).
  C# code reports its run, steps and events with the [coded workflow adapter](https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md).
  Tests run these cases with a workflow host, a persistence store and separate .NET processes. **No Robot has run them.**
  Resumed jobs, Invoke Workflow File with and without Isolated, Start Job, Run Parallel Process and coded workflows
  [remain unverified on a Robot](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#coverage-across-executors).
  Whether Super Initialize in the caller covers a file that is not isolated is therefore still open.
- **Analyzer scope.** SUPER-001 defaults to Error if Super Initialize is missing, disabled or
  runs late. The provider can replay up to 256 early tracking records without their arguments.
  A skipped initializer leaves automatic monitoring inactive. SUPER-007 reports coded entry
  points at Info. See [placement rules and examples](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#workflow-analyzer).
  The [coverage rules and Studio policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md)
  also flag isolated calls, persistence, capture risks and ambiguous telemetry.
  Checking project settings requires a Studio settings reader. Install M.Super.Governance.Activities
  for the [security rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md).
  A clean analysis cannot establish that initialization ran or that Azure received events.
- **Sensitive data.** Enabling capture exposes redacted string snapshots to all applicable extensions
  in that dispatcher. A credential in an ordinary string can survive filtering. Review the
  [capture rules](#what-capture-and-track-event-send) and installed extensions before enabling it.
  If arguments may already have reached Application Insights, [stop capture and review stored events](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md).
  Check [published security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
  for affected packages and upgrade instructions.

### What happens when a workflow ends

At run completion, Super queues the remaining telemetry and asks Application Insights
to drain the queue on a worker thread, even when the root event is hidden.
**Project Settings → App Insights → Flush timeout (seconds)**
limits how long the workflow waits. The default is **5 seconds**. Choose 1–30 seconds. An invalid
setting falls back to 5. A slow send can continue in the background after the workflow returns.

When the Robot logger bound at activation is available, a timed-out batch or observed send failure
produces one warning for that job. Super uses a dedicated worker for a blocking flush, with at most
one such worker per sender. This leaves thread-pool workers available for HTTP responses.
An observed HTTP rejection includes the status code. Delivery warnings omit response bodies and
exception text. A successful flush cannot confirm that every event was ingested. The default queue
is in memory. **Allow offline storage** lets Azure Monitor retry unsent events from readable files
on the Robot. Enable it only on a protected, persistent profile.
During a graceful process exit or plugin unload, Super stops accepting events,
lets calls already in progress finish, sends the last batch and releases the senders it owns.
All clients share one shutdown window capped at the longest configured timeout. The Robot log
reports failures or timeouts during shutdown without repeating a warning for the same batch.
Events can be lost when that window expires or the process is killed. An aborted job may never
emit a terminal root record.

Self-hosted clients can call `AppInsightsActivityExtension.Flush()` after sending custom events.
It uses the same timeout. Replace the old `TelemetryConfiguration` argument with an optional
caller-owned `IAppInsightsEventSink`. A custom sink handles its own downstream delivery.
If the sink throws an ordinary exception while recording an event, Super warns once per sender
and continues offering later events.
[RootFlushTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/RootFlushTests.cs)
and [DeliveryTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/DeliveryTests.cs)
cover final states, timeout behavior, HTTP rejection and shutdown.

### What capture and Track Event send

**Automatic capture** adds argument values to dependencies, and `Arg.*` properties to legacy events, when
**Capture arguments** is enabled. Only input arguments are eligible by default. **Project Settings → Super Extensions →
Capture output arguments** also permits output and In/Out arguments. The profile requests no
variables. Super omits captured values for activities exposing a true **Private** flag and display
names matching the project's `excludedLoggedData` patterns. The fallback patterns are `Private:*`
and `*password*`.

Use **Project Settings → Super Extensions → Activity rules** to limit automatic events by
type, display name or retained designer ID. With any rules configured, only explicitly listed
arguments can reach extensions. See [levels, milestones and examples](https://github.com/marius-bughiu/super-activities/blob/main/docs/activity-rules.md).

**Track Event** sends the event name and explicit properties you supply, even with argument
capture off. Automatic capture exclusions do not suppress those properties. Keep sensitive data
out of display names, event names, property names, free text and exception messages.

Both paths filter sensitive property names and replace recognized sensitive types with markers.
The [redaction policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/redaction-policy.md) masks recognized
values before observers and delivery. Super also
[masks the passwords and secrets](https://github.com/marius-bughiu/super-activities/blob/main/docs/secret-masking.md) that a workflow reads with **Get Credential** or **Get Secret**. For regulated workflows, use `allowListOnly` with reviewed
activity rules and a list of explicit properties. Extension authors upgrading from 1.0.1 should
read `context.Arguments` as string snapshots. Remove casts to the original input types.
You can add name fragments and type names and change the default 1,024-character length limit in
**Project Settings → Super Extensions**. Inspect representative events in an isolated resource
before enabling capture for production data.

See the [detailed rules and examples](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-capture.md),
[SafeCaptureTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/SafeCaptureTests.cs)
and [SafeTelemetryTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs).

## How Super finds extensions

**Breaking change since 1.0.1.** Upgrade **M.Super.Extensions** and
**M.Super.AppInsights.Activities** together. Earlier App Insights packages lack the declaration
required by this version. Remove any copied plugin DLLs from your deployment procedure.

1. Install each extension package as a direct [project dependency](https://docs.uipath.com/studio/standalone/latest/user-guide/managing-dependencies).
   Confirm it appears under `dependencies` in the process's `project.json`, including after
   removing unused packages. App Insights can be the only direct Super dependency.
2. Optionally restrict **Project Settings → Super Extensions → Allowed extension types**.
   Enter exact, case-sensitive full names separated by commas or semicolons. To allow only
   App Insights, enter `Super.AppInsights.Activities.AppInsightsActivityExtension`.
   Blank permits every valid declaration. Wildcards are unsupported.
3. Check `extension inventory` on the **Super Initialize** startup line. It lists the
   selected types, assembly versions and file SHA-256 digests, or `none`. An unavailable file
   has no digest. A dormant App Insights extension still appears in the inventory. Check
   `sinks` on the same line for the active senders.

Super reads the process directory reported by the Robot's job information. A missing directory
or unreadable manifest disables automatic discovery. For each direct dependency, Super asks the
host's [.NET load context](https://learn.microsoft.com/en-us/dotnet/core/dependency-loading/loading-managed)
for an assembly with the package ID as its simple name. For `M.Super.*` it drops the `M.` prefix.
It skips design assemblies and never searches folders. The host resolves the version.
If the host cannot resolve the package assembly, check the installed version and the run log.
The [Robot compatibility matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
separates CLI checks from live verification. Look for `path=Provider binding=initial` in the
runtime fingerprint, `binding=reload` after a persisted workflow loads again and `binding=automatic` in a
workflow that attached without Super Initialize.

To build a portable observer or sink, reference **M.Super.Extensions.Abstractions** alone.
See the [extension contracts and migration guide](docs/extension-contracts.md) for runtime
registration and the [versioning policy](docs/versioning.md) for experimental APIs.

For discovery, declare each public, concrete `IActivityObserver` or `IActivityExtension`
implementation in its own assembly. It needs a public parameterless constructor.

```csharp
using Super.Extensions;
[assembly: SuperExtension(typeof(Contoso.Audit.AuditExtension))]
```

Super checks the allow-list before constructing an extension. In a name collision it keeps the
first instance and logs both assemblies. Only assembly metadata is cached between jobs. The
dispatcher releases discovered disposable extensions at root completion, on unload or on abort
when the runtime delivers the corresponding record. Install only packages you trust. Extension code runs inside the Robot, and a type
name or file digest cannot authenticate its publisher. Review your feeds and
[package signature settings](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification).

### Checking a step before it starts

Put each step directly inside [Super Scope](docs/super-scope.md). An extension implementing
`ISuperScopeInterceptor` can allow, deny or wrap each child before argument evaluation.
Catch `SuperPolicyViolationException` around the scope to handle a denial. Use a nested scope
to check individual steps inside another container. Without registered interceptors all steps
run normally. Check the extension inventory before relying on a policy.

### Observing workflow events

Implement [IWorkflowEventExtension](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-events.md)
to observe run outcomes, handled and unhandled faults, parent activities, bookmark resumptions or
cancellation requests. For automatic discovery, select the categories the extension needs under
**Additional events** on Super Initialize. The default is empty. A self-hosted registration
takes its subscriptions directly from the supplied extensions.

Use `OnActivityStarted` and `OnActivityClosed` in new extensions. The old names
`OnBeforeExecute` and `OnAfterExecute` are obsolete and still work. The runtime stamps
`context.EventTime` in UTC and assigns `context.RecordNumber` before delivery.
`context.Duration` measures the interval from Executing to Closed, Faulted or Canceled
when both records were observed for that activity instance. Check for null before using it.
See [timing and order](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-events.md#timing-and-order).

`context.ActivityState` is the typed activity state. Existing `context.State` strings still work.
Argument capture uses the same activity visibility as ordinary tracking. Enabling capture can
now include matched implementation activities that were previously hidden. Review your
[activity rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/activity-rules.md)
before enabling it. The bundled App Insights extension continues to emit activity completions.

### Migrating a self-hosted workflow

Replace `SuperExtensions.Register` and `Clear` with an explicit list on each `WorkflowInvoker` or
`WorkflowApplication`. Replace `AppInsights.Register` and `RegisterFromProjectSettings` with
`Create` and `CreateFromProjectSettings`. Keep the instances alive until the last run finishes.

```csharp
using var telemetry = AppInsights.CreateFromProjectSettings(settings);
var invoker = new WorkflowInvoker(root).UseSuperExtensions(
    root, new[] { telemetry }, captureArguments: telemetry.CapturesArguments,
    projectSettings: settings);
invoker.Invoke();
```

The host owns the supplied instances. Registration takes a snapshot of the list.
`SuperRuntime` is obsolete. Use `context.Run` in extension callbacks and
`SuperExtensions.ContextForRun(context)` inside an activity for
[job and trace identity](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-context.md).
The new fields are available locally to extensions. Pass a settings reader
to the host overload to configure redaction, capture, volume and the failure threshold. In an activity,
use `SuperExtensions.ForRun(context)` to read the current registry. In extension callbacks,
read `context.Settings`. The legacy attached-property APIs are obsolete.
[Migrate existing custom hosts](https://github.com/marius-bughiu/super-activities/blob/main/docs/activity-rules.md#decision-for-existing-extensions)
before moving their workflows to a standard XAML reader.

## What happens if initialization or an extension fails

Super Initialize registers a default workflow extension. If the provider is unavailable or
fails its instance check, Super tries a compatibility hook and logs `path=Reflection` on success.
That hook and service lookup after a reload depend on internal runtime members.
By default, the workflow continues after an attach failure. Check the Robot warning for the
failed step, runtime member and version. Enable **Project Settings → Super Extensions → Fail
the job if Super can't attach** to have Super Initialize throw a `SuperAttachException` that
a Try Catch can handle. A failed automatic rebind during load always lets the workflow continue.
If the executor logger is unavailable, inspect `SuperExtensions.StatusForRun(context)`
inside an activity or `SuperExtensions.GetAttachStatus(workflowInstanceId)` for a recent
attempt. Coded diagnostics also have an [EventSource fallback](docs/diagnostics.md).

[IdempotentAttachTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/IdempotentAttachTests.cs)
cover retries after failure and repeated initialization. The first successful Super Initialize
seals the list for that workflow. A host-supplied dispatcher keeps its capture setting.

The dispatcher catches callback exceptions and continues with the other extensions. By default,
10 consecutive failures in the same callback or `AppliesTo` check disable that extension for the
rest of the run. Change **Extension failure threshold** in **Project Settings → Super Extensions**.
An extension still runs inside the process and can block or affect the workflow.
See [AttachFailureTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/AttachFailureTests.cs)
and [FailureIsolationTests](https://github.com/marius-bughiu/super-activities/blob/main/tests/Super.Extensions.Tests/FailureIsolationTests.cs).

## Building from source

To build a separate UiPath activity library, try the [local activity package starter](samples/activity-package).
It generates a C# activity, Studio designer, workflow tests and a package for a local feed.
For a portable observer, the [extension starter](samples/extension) generates a library and
workflow tests that verify registration and discovery against this checkout.

Install the .NET 10 SDK. The activity assemblies, Core and Abstractions target `net6.0`.
The [Super CLI](docs/cli.md) bundles both portable libraries and runs separately as a .NET 10 tool.
The SDK resolves package versions from `Directory.Packages.props` and uses a repository-local cache.

```powershell
dotnet restore --locked-mode
.\pack.ps1   # builds local packages in .\artifacts
dotnet nuget add source <repo>\artifacts -n super-local
```

See the [contribution guide](https://github.com/marius-bughiu/super-activities/blob/main/CONTRIBUTING.md)
for build and test commands, activity examples and pull request guidance. Follow the
[security policy](https://github.com/marius-bughiu/super-activities/security/policy)
to report suspected vulnerabilities privately.

## Get help and support the project

Use the [issue forms](https://github.com/marius-bughiu/super-activities/issues/new/choose)
for bugs and feature requests. Share a small example with synthetic data. Report suspected
vulnerabilities [privately](SECURITY.md#report-a-vulnerability-privately).

If Super Activities helps your team, you can [sponsor the maintainer on GitHub](https://github.com/sponsors/marius-bughiu).
Sponsorship is optional.
