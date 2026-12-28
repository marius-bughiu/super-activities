# Changelog

Each package has its own versions. See [published releases](https://github.com/marius-bughiu/super-activities/releases)
for the history of shipped packages and [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
for affected and patched versions.

## Unreleased

- The [security review pack](docs/security/README.md) has a page for each package with its
  connections, data, local files, secrets, permissions and failure behavior. It adds a threat
  model, a [hardening checklist](docs/security/host-hardening.md) for Robot machines with a
  tested NuGet.config, and a [control mapping](docs/security/control-mapping.md) for four standards.
  The Azure SDK in M.Super.AppInsights.Activities makes requests of its own, such as usage statistics
  to Microsoft. The pack names [two variables](docs/security/M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds)
  that stop them.

- [One signed policy for all robots](docs/signed-policy.md). Publish it as an Orchestrator asset, a bucket file or a local file.
  Every job applies it above its own settings, and it can only make them stricter. `super policy` signs, checks and tests it.
  Reads from a real Orchestrator are [not verified yet](docs/robot-compatibility.md#verify-the-signed-policy).
- [Presets for OpenTelemetry backends](docs/opentelemetry-backends.md) in M.Super.OpenTelemetry.Activities supply the paths
  and the header for the key. Select one for a Collector, Azure Monitor, Datadog, Grafana Cloud, Honeycomb, New Relic,
  Dynatrace, Elastic, Splunk Observability, Sentry or Prometheus, and enter the address and the key.
- [`super trace`](docs/trace-command.md) shows the activities, faults and slowest steps of a job from Application Insights,
  Log Analytics, Tempo, Jaeger or a folder of failure snapshots. It names the workflow file and IdRef of a fault and how
  certain they are. `super mcp` offers the same to coding agents through a read-only MCP server. Live systems are
  [not verified yet](docs/robot-compatibility.md#job-traces).
- [`super access usage-report`](docs/access-report.md) lists the systems that each process used, with counts and the first
  and last time, from the security events of a SIEM or a file. With the grants of Orchestrator it finds access of robot accounts
  that no event used. The CSV files can go into an access review. Live systems are
  [not verified yet](docs/robot-compatibility.md#verify-the-access-report-on-live-systems). Try the
  [sample](samples/access-report/README.md).
- [M.Super.Messaging.Activities](docs/messaging.md) publishes and receives messages through
  Kafka, RabbitMQ and Azure Service Bus. Each broker has its own package and connection
  scope. A message stays with the broker until the workflow acknowledges it. The
  [dispatcher sample](samples/messaging-dispatcher/README.md) fills an Orchestrator queue.
- [M.Super.Testing.Activities](docs/testing-activities.md) helps to test workflows. **Diff Data Tables** compares tables by
  key, **Verify Snapshot** compares text or JSON with a golden file, **Inject Fault** fails a step in test runs only
  and **Check Activity Runs** checks a flight recording. Try the [test cases](samples/test-cases/README.md).
- [Metrics](docs/metrics.md) of activities, faults, jobs, queue transactions and retries go from M.Super.OpenTelemetry.Activities to any
  OTLP backend, also to Prometheus without a series per job. **Record Metric**, **Increment Counter** and `SuperCode` add your own
  values. A run on a Robot is
  [not verified yet](docs/robot-compatibility.md#verify-metrics). Try the [sample](samples/metrics/README.md).
- [Log messages](docs/logs.md) can go to any OTLP backend with the trace and the span that they belong to. M.Super.OpenTelemetry.Activities
  sends the messages of Log Message activities after redaction. This is off by default. A run on a Robot is
  [not verified yet](docs/robot-compatibility.md#verify-log-messages).
- [Detection rules](detections/README.md) for the security events of robots and the audit of Orchestrator, in Sigma, for Microsoft
  Sentinel and for Splunk. They also find jobs and robots that send no events. The Sigma rules are tested with sample events. The
  queries in KQL and SPL are [not verified yet](docs/robot-compatibility.md#verify-the-detection-rules).
- [Start Span, Add Span Attributes, Add Span Event and Record Exception](docs/custom-spans.md) add your own
  spans, values and events to the trace of a job. They are in M.Super.OpenTelemetry.Activities and also work with
  Application Insights. Try the [sample](samples/custom-spans/README.md).
- [Suspended jobs and separate workflows](docs/workflow-attachment.md#persistence) stay connected. Each part of a
  suspended job sends its own job span with a link to the part before it and waits briefly for its events before
  a save. A workflow that receives a trace context in `in_TraceParent` attaches without Super Initialize if it contains
  an activity of a package that uses Super Extensions. **Automatic attach** in Project Settings changes or turns off this rule. Try the
  [child workflow sample](samples/child-workflow/README.md). Robot runs are
  [not verified yet](docs/robot-compatibility.md#coverage-across-executors).
- Application Insights gets each job as [one transaction](docs/app-insights-transactions.md), with a request
  for the job and a dependency for each activity. **The custom event per activity is off by default.** Set
  **Legacy events** while your queries still read it. Exceptions need **Activity faults** and exact nesting
  needs **Activity hierarchy** under **Additional events** on every Super Initialize. Existing workflows log a
  `SUPER-D010` warning until you select them. Follow the
  [migration](docs/app-insights-transactions.md#move-from-the-events-of-version-1).
- An [Azure template](docs/app-insights-workbook.md) in M.Super.AppInsights.Activities adds a workbook, query functions and alert rules
  for failed jobs, silent processes and the daily cap. The rules are off until you turn them on. The template and the queries are
  [not verified in Azure yet](docs/robot-compatibility.md#verify-the-application-insights-workbook).
- A signed [audit trail](docs/audit-trail.md) keeps the security records of each job as a hash chain.
  **M.Super.Audit.Activities** signs checkpoints with Azure Key Vault, AWS KMS or a local certificate and stores
  them in an Azure container or S3 bucket that refuses changes. `super audit verify` names the first record that was changed,
  removed or reordered and each job without a chain. Start with the [sample settings](samples/audit-trail/README.md).
  Live accounts are [not verified yet](docs/robot-compatibility.md#verify-the-audit-trail).
- [Evidence of a control](docs/audit-evidence.md) in that trail. **Seal Evidence** records keyed hashes of inputs and outputs and never a
  value. **Attach Evidence File** stores a copy of a report or a screenshot. `super audit verify` finds a file that was changed or removed.
- [AI audit records](docs/ai-audit-records.md) say which job and step called a model, a tool or an agent, how the
  call ended and who approved it. **Write AI Audit Record** in M.Super.Audit.Activities covers calls of other
  activities. Custom activities, extensions and coded workflows use `TryRecordAiCall`. A record contains a keyed
  hash of the prompt and the answer, or nothing without a key. Try the [sample](samples/ai-audit/README.md).
- [Trace context](docs/trace-context.md) connects jobs with their callers. Super Initialize continues the
  trace in `TRACEPARENT` or in a job argument. **Get Trace Context** and **Inject Trace Context** pass it
  to HTTP services, jobs and queues, and **Link Trace From Item** links a queue item to the job that added
  it. Try the [dispatcher and performer sample](samples/trace-context/README.md).
- A [run summary](docs/run-summary.md) reports each run in one record with exact activity counts, the
  slowest activities, exceptions, transactions and delivery counters. M.Super.Diagnostics.Activities sends
  it by default to Application Insights, the OpenTelemetry job span and your own sinks. **Get Run
  Summary** reads it in the workflow. Try the [sample](samples/run-summary/README.md).
- [Capture levels](docs/capture-level.md) can change per process without publishing. Set
  `SUPER_EXTENSIONS_CAPTURE_LEVEL` or an asset. **Set Capture Level** in M.Super.Diagnostics.Activities
  changes the level for a part of a workflow. An administrator can set a limit in the machine file.
- [Coded workflows](docs/coded-workflows.md) report their run, steps, scopes and events to every
  Super extension with `SuperCode` in **M.Super.Extensions**. Copy one adapter file into the
  project. Try the [sample](samples/coded-workflow/README.md).
- [M.Super.Mcp.Activities](docs/mcp.md) uses Model Context Protocol servers on the Robot or behind an HTTPS address,
  without Integration Service. **MCP Client Scope** starts or connects to a server. **List MCP Tools**, **Call MCP
  Tool**, **List MCP Resources**, **Read MCP Resource** and **Get MCP Prompt** use it. A project must first allow the
  server and each tool in its settings. Each call leaves an audit record. Try the [sample](samples/mcp-client/README.md).
- [M.Super.CodingAgents.Activities](docs/coding-agents.md) runs Claude Code and the Codex CLI in a workflow. **Coding Agent Scope**
  sets the folder, the access and the limits. **Run Coding Agent** gives a prompt to the agent and returns the text, a
  structured answer, the usage and the session. The agent can only read files by default, and it gets
  only the variables of the robot that programs need to start. Try the [sample](samples/coding-agents/README.md).
- [AI usage and budgets](docs/ai-usage.md) in **M.Super.Governance.Activities** count the AI calls of each job and
  estimate their UiPath units. The numbers are estimates and not billing data. They reach Application Insights,
  OpenTelemetry, the security event files and your own sinks. A budget for a job or a process is reported when it is
  used up. **Get AI Usage Summary** can stop a workflow before its next AI step then, and the MCP activities and
  **Run Coding Agent** stop on their own. Try the [sample](samples/ai-budget/README.md).
- [M.Super.Governance.Activities](docs/security-rules.md) adds eight Workflow Analyzer
  rules for hardcoded credentials, insecure transport, SQL and commands built from values,
  and credentials that reach a log. Five more report risky use of AI, such as AI output that becomes a command or a query
  without a check, MCP servers without an exact version and coding agents that start without their permission checks.
  The [sample policy](docs/governance.md) lists them with their parameters. They are
  [not verified in Studio](docs/robot-compatibility.md#security-rules-in-studio) yet.

- [Redaction](docs/redaction-policy.md) recognizes passwords in connection strings and URLs,
  and tokens of more providers, such as GitLab, Slack, Stripe, OpenAI, Anthropic and UiPath.
- Super [masks secret values](docs/secret-masking.md) that a workflow reads with **Get Credential**, **Get Secret** and similar
  activities, wherever they occur in arguments, names, exception messages and events. Values of 8 characters or more become
  `[redacted:secret]`. A run on a Robot is [not verified yet](docs/robot-compatibility.md#verify-secret-masking).
- [M.Super.DataProtection.Activities](docs/data-protection.md) removes personal data on the
  Robot without a server or Super Initialize. It adds **Redact Text**, **Mask Value**,
  **Tokenize Value**, **Detokenize Value** and **Hash for Join**. The [token
  format](docs/token-format.md) is documented with test vectors. Try the
  [sample](samples/data-protection/README.md).
- [M.Super.Data.Activities](docs/data-files.md) reads and writes Parquet, Avro and YAML files
  without native libraries. DataTables keep their column types and missing values, **For Each
  Data Batch** processes large files with bounded memory, and CSV files convert to and from
  Parquet. Try the [sample](samples/data-files/README.md). The page about
  [target frameworks](docs/target-frameworks.md) explains why packages stay on .NET 6.
- [M.Super.Banking.Activities](docs/bank-files.md) reads bank statements in camt.052, camt.053, camt.054, MT940
  and BAI2 into the same tables and checks their balances and totals. **Create Payment File** writes
  SEPA credit transfers (pain.001) and refuses the whole file if one payment is wrong. **Read Payment
  Status Report** reads the answer of the bank. Try the [sample](samples/bank-statement/README.md).
- [M.Super.SecOps.Activities](docs/ioc-toolkit.md) works with indicators of compromise
  without a network connection. **Extract IOCs** finds addresses, domains, URLs, email
  addresses, hashes, CVE identifiers and ATT&CK techniques, live or defanged. Seven more
  activities defang, refang, normalize, classify and match them, and write and read
  STIX 2.1 bundles. Try the [sample report](samples/ioc-report/README.md).
- [M.Super.Edi.Activities](docs/edi.md) reads, writes, splits and acknowledges X12 and EDIFACT files.
  Your own JSON map turns segments into named fields and tables, and the same map writes new files. The activities check
  counts and control numbers and write 997, 999 and CONTRL. Try the [sample](samples/edi-orders/README.md).
- **Get Server Certificate**, **Get Certificates From Store** and **Check Certificate Expiry** in
  M.Super.SecOps.Activities [find certificates that end soon](docs/certificates.md). An expired certificate or a wrong
  name is reported and does not fail the step. Revocation is not checked.

- [M.Super.OpenTelemetry.Activities](docs/opentelemetry.md) sends each job as one trace to
  an OTLP/HTTP collector. The standard `OTEL_*` variables override project settings.
  Try the [sample with a local collector](samples/opentelemetry/README.md).
- Security events can also go to the [Windows event log and ETW](docs/event-log.md) and on Linux
  to standard output. Each one has the process ID and creation time of the executor, so a query can
  find the job behind an alert of an endpoint product. The [samples](samples/event-log) cover Azure
  Monitor Agent, Splunk, Windows Event Forwarding and Microsoft Defender.
- Security events can go to [Splunk Enterprise and Splunk Cloud](docs/splunk.md) through the HTTP Event
  Collector, with an optional check that they are indexed. **Send Splunk Event** sends business events to Splunk
  alone. The tests use a model of the collector. A real instance has not been tested yet.
- **Forward Orchestrator Events** sends the [audit and the job events of Orchestrator](docs/orchestrator-events.md) to the
  same destinations, for deployments without Data Export. A checkpoint in an asset moves only after every destination has
  confirmed. **Read Orchestrator Audit Events** and **Read Job Events** return the events to a workflow. The
  [Super Audit Forwarder](samples/super-audit-forwarder/README.md) is a process for a time trigger. No live tenant has been tested yet.
- Security events can go to [Microsoft Sentinel](docs/sentinel.md) through the Logs Ingestion API. A Robot signs in with a
  managed identity, a federated token, a certificate or a secret. The package contains an Azure template for the
  table, the data collection rule and the query functions. Nothing has been sent to a real workspace yet.
- Security events can go to a [syslog receiver](docs/syslog.md) over TLS, as JSON, CEF or LEEF 2.0. This is the way into a SIEM
  without another input, also in a closed network. No real receiver has been tested yet.
- [M.Super.Calendar.Activities](docs/business-calendar.md) adds eight activities for
  business days, business hours, SLA deadlines and cron times. They share one calendar with
  a time zone and holidays from files, tables, downloaded text or an Orchestrator calendar.
  They handle clock changes and do not depend on the Robot's time zone.

- [M.Super.Json.Activities](docs/json-activities.md) adds eight activities to query, change
  and compare JSON and to process large JSON Lines files in batches. Try the
  [order](samples/json-order) and [large file](samples/json-lines) samples.
- [M.Super.Siem.Activities](docs/security-events.md) records selected workflow
  actions and run outcomes as [versioned JSON lines](docs/telemetry/security/1.2.0.md)
  for a SIEM. Only the operator of the machine can enable it. **Send Security Event**
  adds business events and **Test Security Sink** checks the destinations.

- The [cryptography inventory](docs/security/cryptography.md) lists each algorithm in
  shipped code with its key and implementation. MD5, SHA-1, DES, TripleDES and RC2 now
  stop the build. The only exceptions are SHA-1 in SPDX reports and STIX identifiers, where
  the format requires it.
  CI also runs the tests with the Windows FIPS policy on. Super is not FIPS validated.
- [M.Super.Coordination.Activities](docs/coordination.md) keeps jobs on different
  robots from using the same resource at once. It adds **Lock Scope**, **Semaphore
  Scope**, **Ensure Single Instance**, **Acquire Lock** and **Release Lock** on SQL
  Server, PostgreSQL, Redis or Azure Blob Storage. [Run Once](docs/run-once.md) skips a
  side effect that an earlier job has finished. [Rate Limit Scope and Circuit Breaker Scope](docs/resilience.md)
  share a rate limit and the state of a failing system between all robots. Try the
  [sample](samples/coordination/README.md).

- [Send GraphQL Request](docs/graphql.md) in M.Super.Http.Activities sends variables separately,
  keeps partial data on GraphQL errors and can collect a limited number of pages.

- [M.Super.Http.Activities](docs/signing.md) adds **Create JWT**, **Validate JWT**,
  **Sign AWS Request** and **Verify Webhook Signature** with presets for Standard Webhooks,
  GitHub, Stripe, Slack and Shopify.

- [M.Super.Http.Activities](docs/oauth.md) adds **Get OAuth Token** to acquire
  and reuse OAuth 2.0 tokens for custom APIs and **Clear Token Cache** to
  remove cached tokens.

- [Failure snapshots](docs/failure-snapshot.md) add local reports with the
  activity path, available designer IDs, filtered exception chains and recent
  transitions. Try the [REFramework Catch example](samples/reframework-failure).

- [M.Super.Diagnostics.Activities](docs/flight-recorder.md) keeps a bounded
  history in memory and reports the last steps of a failed workflow. Read
  or flush it explicitly in a Catch block. Recording starts off.

- [M.Super.Config.Activities](docs/configuration-activities.md) loads typed
  settings before work starts, reports the winning source and checks assets
  and queues. Try the [REFramework migration](samples/reframework-config/README.md).

- [Feature flags](docs/feature-flags.md) turn steps of a process on or off without a new version, for all jobs or for a
  share of the Robots. If the flags cannot be read, the job continues with a default value.

- [M.Super.Guardrails.Activities](docs/guardrails.md) screens prompts, marks
  untrusted text, checks reply policies and produces plain text previews offline.
  The checks can miss harmful content. Keep independent authorization controls.
- [Get Job Provenance](docs/job-provenance.md) reports package hashes, signer
  certificates and assemblies observed during a job. Installing M.Super.Audit.Activities
  as a direct dependency enables collection at Super Initialize, including host and
  process metadata. Review sink access and retention before enabling it.
- [Workflow Analyzer](docs/governance.md) warns about repeated initialization,
  isolated calls, persistence and capture risks. The policy template requires
  M.Super.Extensions and first-step initialization.
- [Super CLI](docs/sarif.md) maps Workflow Analyzer findings to XAML lines
  and exports SARIF for GitHub Actions, Azure Pipelines and other importers.
- [super scan](docs/scan.md) lists the processes in folders, Git repositories, packages or a feed. It reports their
  compatibility, .NET, Minimum Robot version, packages, Super Initialize, hosts and hardcoded secrets as CSV, JSON and SARIF.
- Three [skills for coding agents](docs/agent-skills.md) inventory a local UiPath project even without the CLI, plan sink
  settings and inspect sanitized local failure snapshots. Project edits require explicit approval.
  [Client installation and end-to-end checks](docs/robot-compatibility.md#agent-documentation) remain open.
- [super guard](docs/agent-guard.md) checks the `uip` commands of coding agents from their hooks and writes
  an audit record for each decision. Templates cover Claude Code, Codex, Copilot CLI, Gemini CLI and Antigravity.
- [super provenance check](docs/provenance.md) fails in CI if a file that a coding agent wrote or changed has no recorded review of
  its last content. The [guardrail kit](samples/agent-guardrails/README.md) has a pre-commit hook and templates for GitHub Actions and
  Azure Pipelines, and the [hardening guide](docs/agent-hardening.md) names a source for each recommendation.
- [Super CLI](docs/project-sbom.md) generates CycloneDX and SPDX inventories
  for UiPath workflows. Use the same command locally, in GitHub Actions or in Azure Pipelines.
- [M.Super.Json.Activities](src/Super.Json.Activities) adds Validate JSON Schema.
  Check JSON text, a JSON token or a dictionary before adding a queue item. Collect
  violations with JSON Pointers or raise one business exception.
- [M.Super.Extensions.Core](docs/orchestrator.md) provides the Orchestrator API client
  and outbound HTTP transport without a workflow engine. Extensions restores Core and
  Abstractions from NuGet. The [Super CLI](docs/cli.md) bundles both libraries and adds
  `super jobs` to list jobs in one Orchestrator folder.
- [Outbound HTTP settings](docs/outbound-http.md) configure proxy, private CA,
  mTLS and timeouts for Application Insights and other HTTP sinks using the
  shared factory. Check Super Connections reports network results per destination.
- **M.Super.Extensions** adds [Get Super Status](src/Super.Extensions/Documentation/activities/GetSuperStatus.md).
  Check initialization, loaded extensions and delivery counts in the workflow. The
  [diagnostic codes](docs/diagnostics.md) identify startup, failures and the run summary.
- [Per-environment configuration](docs/configuration.md) supports job variables, named
  assets, workflow inputs and protected machine defaults. Operations can disable
  all tracking or individual extension types without republishing.

- [M.Super.Extensions.Abstractions](docs/extension-contracts.md) supplies workflow-neutral
  contracts for batch sinks and observers. Existing extension binaries can resolve the moved
  types through the runtime.
- All packages have [independent API and release checks](docs/versioning.md),
  package-specific READMEs and changelogs, XML documentation, dependency notices and
  portable symbols. Super Initialize and Track Event have distinct icons and property help.
- The four activity packages include [Studio reference pages](docs/package-docs.md) under
  `content/docs/`. App Insights also includes troubleshooting and queries for both event formats.
- **M.Super.Extensions and M.Super.AppInsights.Activities** add
  [telemetry conventions 1.2.0](docs/telemetry/1.2.0.md). **Use versioned dimensions**
  changes custom dimension names and includes the job GUID when available. It defaults
  to off. In both formats, update queries for caller properties beginning with `uipath.`
  or `io.github.marius_bughiu.super.` to include the new `io.github.marius_bughiu.super.property.` prefix.
- **M.Super.Activities 2.0.0** will remove the Write Message sample and its designer.
  [Replace the sample](src/Super.Activities/README.md) while 1.0.1 is still installed.
  [Retry With Backoff](src/Super.Activities/Documentation/activities/RetryWithBackoff.md)
  adds bounded retry delays, exception filters, a condition and cleanup.
  [Poll Until](src/Super.Activities/Documentation/activities/PollUntil.md) waits for a file,
  a remote job or another value within a time limit and returns the typed result.
  [Validate Arguments](src/Super.Activities/Documentation/activities/ValidateArguments.md)
  and [Validate Data Table](src/Super.Activities/Documentation/activities/ValidateDataTable.md)
  collect every problem in the input and raise one business exception or return the list.
  [Render Template](src/Super.Activities/Documentation/activities/RenderTemplate.md),
  [Render Template File](src/Super.Activities/Documentation/activities/RenderTemplateFile.md) and
  [Validate Template](src/Super.Activities/Documentation/activities/ValidateTemplate.md)
  build text and HTML from a template and the data of a workflow.
- **M.Super.Extensions** uses per-workflow registration. Follow the
  [upgrade instructions](README.md#how-super-finds-extensions) for custom hosts and extensions.
  SUPER-001 now requires Super Initialize first in every XAML entry point and test case.
  [Review placement](docs/robot-compatibility.md#workflow-analyzer) before publishing.
  Coded entries receive an informational SUPER-007 message.
- **M.Super.Extensions and M.Super.AppInsights.Activities** support [activity rules](docs/activity-rules.md)
  for telemetry levels, argument allow-lists, static milestones and screenshot preferences.
  Legacy attached-property APIs are obsolete. No screenshots are captured.
- **M.Super.Extensions** [registers a workflow provider](docs/workflow-attachment.md) before
  execution and can discover extensions again at load. Keep Super Initialize first. Early
  records replay without arguments. Verify the attachment path on your Robot before rollout.
- **M.Super.Extensions** adds [workflow event subscriptions](docs/workflow-events.md)
  and typed activity states. For project discovery select the required **Additional events**
  on Super Initialize. Capture now includes the same activities as ordinary tracking. Review
  activity rules for newly visible implementation activities.
- **M.Super.Extensions** reports [activity timing and delivery order](docs/workflow-events.md#timing-and-order).
  Use `OnActivityStarted` and `OnActivityClosed`. The original names still work and are obsolete.
  For delayed fault decisions in earlier source builds, read the first record number from
  `FirstPropagationRecordNumber`. The callback's `RecordNumber` now identifies the decision.
- **M.Super.Extensions** exposes [per-workflow job and trace identity](docs/run-context.md).
  Replace obsolete SuperRuntime calls with the activity and callback APIs.
- **M.Super.AppInsights.Activities** supports [standalone Track Event](docs/app-insights-connection.md#track-event)
  with typed Event Properties rows, workflow identity and a run operation ID when available.
  Blank event names are rejected and Track Event no longer generates an automatic event for itself.
  Earlier source builds used a single `Properties` expression. Move its entries to `EventProperties`.
- **M.Super.AppInsights.Activities** switches to Azure Monitor OpenTelemetry. Review
  [identity and storage settings](docs/app-insights-connection.md) and
  [runtime compatibility](docs/app-insights-exporter.md) before upgrading the pair.
- **M.Super.AppInsights.Activities** timestamps automatic events at completion and includes
  [DurationMs](README.md#activity-duration) when a matching start was observed. Custom sinks
  can implement the timestamped `TrackEvent` overload.
- Both package READMEs and release notes now point to the
  [telemetry remediation guide](docs/telemetry-remediation.md) and advisory index.
  No patched version is claimed by this unreleased entry.
