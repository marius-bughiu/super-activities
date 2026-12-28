# Super Activities roadmap

> **Status:** proposal for discussion · **Last reviewed:** 2026-12-16 · <!-- GEN:COUNTS -->20 epics, 167 items<!-- /GEN:COUNTS -->
>
> Every item below is a GitHub issue with type, area, package, priority, horizon and size labels. Epics are parent issues
> and the items are their sub-issues. Comment on an issue to discuss it; this file is the overview.

## Contents

- [In short](#in-short)
- [Where Super fits](#where-super-fits)
- [Principles](#principles)
- [Gap analysis](#gap-analysis)
- [Roadmap at a glance](#roadmap-at-a-glance)
- [Package map](#package-map)
- [Epics](#epics)
- [Labels](#labels)
- [How this roadmap was built](#how-this-roadmap-was-built)

## In short

- **Fix the foundation first.** Super Initialize must never fault, abort or duplicate a job, must load only explicitly
  registered extensions and must run on .NET 8 robots and on the .NET 10 robots that Studio 2026.10 targets by
  default. The P0 items are hardening work on the shipped packages:
  - a fail-safe, idempotent attach that loads only registered extensions
  - isolation of extension failures, so they can never abort a job
  - .NET 8 and .NET 10 support, backed by a CI test matrix
  - data protection for captured arguments
  - a bounded, non-blocking job-end flush in the App Insights sink
  - a hardened release pipeline, plus advisories and remediation guidance for the shipped 1.0.x packages
  - the App Insights SDK migration, because the classic SDK retires in March 2027
- **Grow from a telemetry add-on into a robot-side runtime for cross-cutting concerns:** OpenTelemetry traces and metrics,
  security events for any SIEM, tamper-evident audit evidence, redaction by default and runtime policy. These are designed
  to run wherever the robot runs, including standalone Orchestrator, Automation Suite, Public Sector and air-gapped sites;
  the support matrix (FND-06) records what has been tested. UiPath's own exports (Data Export, Insights, the
  OpenTelemetry preview) aren't available in every deployment, and their trace export covers agents and Maestro.
  As of December 2026, activity-level RPA data otherwise leaves the platform only as robot logs.
- **Make Super agent-ready.** Ship agent-readable docs inside each package, a `super` CLI (inject, verify, diff, SBOM,
  SARIF, trace retrieval, MCP mode) and guardrails for coding agents that edit or operate UiPath estates. Add governed
  activities for running coding agents, MCP clients and guardrail checks inside automations.
- **Fill enterprise gaps UiPath leaves open,** in focused packages: cross-robot locks and idempotency, typed
  configuration, message brokers, OAuth and request signing, cross-platform SOAP, OData, e-invoicing, bank files, EDI,
  HL7/FHIR and offline document generation.
- **Don't clone what UiPath ships.** Office/PDF basics, TOTP, secret-vault fetch, MCP server hosting, GenAI prompt
  activities, and job and queue dashboards are already covered by UiPath or the Marketplace. General SOAR playbooks are
  left to dedicated SOAR tools.

## Where Super fits

`M.Super.Extensions` adds something for which no UiPath equivalent was found (December 2026): **one activity at the
top of a workflow (Super Initialize) lets any referenced package observe every activity that runs in that workflow
instance**, with no change to the rest of the workflow. C# code reports its steps through an
[adapter](docs/coded-workflows.md). A resumed job and a workflow that receives a
[trace context](docs/trace-context.md#start-an-isolated-or-separate-workflow) attach again on their own. Runs on a Robot are not verified yet.

Today this powers one sink (Application Insights). The same mechanism can carry traces, metrics, security events, audit
evidence, run summaries and policy checks, configured through project settings, environment variables and Orchestrator
assets, and enforced at design time by Workflow Analyzer rules.

Two technical facts shape the whole roadmap:

1. **The hook only observes.** It is a CoreWF tracking participant. Records arrive after an activity's work item ran, and
   an exception thrown from the participant aborts the workflow instance, so Try Catch can't handle it. Anything that must
   block, wrap or retry an activity is built as a scope activity (see [Super Scope](#extension-platform-v2)) or a design-time
   rule, never as a tracking callback. For HttpClient egress, a spike checks whether a `DiagnosticListener` can stop a
   request before it is sent.
2. **Super targets Studio Desktop and the Robot.** Studio 2026.10 creates .NET 10 projects by default; .NET 8 (Robot 24.10)
   and .NET 6 (Robot 22.4) projects remain common, so the packages have to cover all three.

## Principles

1. **Foundation before features.** Nothing ships on top of a hook that can fault a job, leak a secret or double-count
   events.
2. **Robot-side and customer-controlled.** Features must work on standalone Orchestrator, Automation Suite, Public Sector
   and air-gapped sites, without Insights, Data Export, Integration Service or an organization admin, and send data only
   to destinations the customer chooses.
3. **Complement UiPath, never clone it.** Avoid crowded areas, reuse UiPath concepts (assets, credential stores, storage
   buckets, Automation Ops policies) and never reuse UiPath activity names or analyzer rule prefixes (Super rules use
   `SUPER-…`).
4. **Secure and private by default.** Redaction must run before any extension sees a value. No secrets in published
   packages. Telemetry must fail open and never break a job; controls state explicitly whether they fail open or closed.
5. **Agent-ready.** Every package ships docs that coding agents can read, every tool has machine-readable output, and
   failure context is retrievable by job key.
6. **Small, focused packages with MIT-compatible dependencies.** Licensing traps are checked as part of acceptance: some
   PDF and JSON Schema libraries are AGPL or fee-licensed, depending on the version, and the SAP and IBM MQ clients are
   proprietary and supplied by the customer.

## Gap analysis

The snapshot below is from December 2026. Each roadmap issue cites its sources, and claims that couldn't be confirmed are
marked "(unverified)" in the issue.

### Gaps in UiPath's offering

| Need | What UiPath offers today | What's missing | Epic |
| --- | --- | --- | --- |
| Activity-level traces in the customer's own APM | Robot 2026.10 records RPA activity traces but sends them only to the UiPath platform; otherwise activity-level data leaves only as robot logs. The OpenTelemetry export (preview) and Data Export's trace stream cover agent, LLM and Maestro traces, need an Insights-enabled tenant, an org admin and a publicly reachable endpoint, and aren't available in all deployments. | Per-activity spans, metrics and W3C context for RPA jobs, sent over OTLP to any backend, including private and on-prem collectors | [OpenTelemetry for RPA](#opentelemetry-for-rpa) |
| Production-grade App Insights | Server-side NLog targets on Automation Suite and standalone Orchestrator (logs, not spans). This repo's sink uses the classic SDK, which Microsoft retires on 2027-03-31. | Correlated requests, dependencies and exceptions per job; Entra ID ingestion; a supported SDK | [Application Insights v2](#application-insights-v2) |
| Triage without switching robots to Verbose | Log level per user or robot account, with per-process environment overrides on Robot 2025.10 and later (coverage of the log level unverified); Verbose activity logs capped at 10,000 per executor; recordings only for unattended jobs | Per-activity capture levels, a flight recorder flushed on failure and agent-readable failure snapshots | [Diagnostics and logging](#diagnostics-and-logging) |
| Redaction of robot data leaving the platform | The Private flag (not in cross-platform projects) and `excludedLoggedData` for UiPath's own logs; AI Trust Layer PII masking for LLM calls; a PII Filtering activity that needs Integration Service | A redaction and tokenization pipeline in front of every sink, plus offline workflow activities | [Data protection by default](#data-protection-by-default) |
| Shared resources across robots | Queues and assets; Retry Scope with a fixed interval (HTTP Request has backoff) | Distributed locks, idempotent side effects, shared rate limits and circuit breakers; generic backoff | [Cross-robot coordination and configuration](#cross-robot-coordination-and-configuration), [Building blocks](#building-blocks-in-msuperactivities) |
| Typed, environment-aware configuration | Assets (including JSON assets) and the Config.xlsx pattern | Layered, schema-validated configuration and feature flags | [Cross-robot coordination and configuration](#cross-robot-coordination-and-configuration) |
| Data formats | Serialize and Deserialize JSON | JSON Schema, JSONPath and patch; Parquet, Avro and YAML; business calendars; comparison-based test helpers | [Data utilities and testing](#data-utilities-and-testing) |

### Coding agents

UiPath now covers building automations with coding agents well: the `uip` CLI, UiPath skills, the Studio Coding Agents
tab, AGENTS.md generation, package docs mirrored to `.local/docs/packages`, and `uip mcp serve`. The gaps are around
Super itself and around governance:

- **Super is invisible to agents.** No agent-readable package docs, no machine-readable failure context, no way to roll
  Super out across hundreds of projects without hand-editing XAML.
- **Agents operating a tenant are hard to govern.** UiPath documents that an agent using the CLI gets the signed-in
  identity's permissions and that audit records only that identity. Its governance policies (preview) cover product
  features, workflow access and compliance standards, and document no control over individual CLI commands. Teams need
  allow/deny hooks, an audit trail and provenance for agent-authored changes.
- **Reviewing XAML is noisy.** The CLI's diff commands are documented as opening Studio's visual diff on Windows, with
  no text or JSON output. Agents and reviewers need semantic, text-based diffs and compact digests.
- **Automations have no documented, governed robot-side way to use coding agents or MCP.** UiPath documents no step that runs
  coding-agent CLIs (Claude Code, Codex and others) headless inside the calling job; its Claude and Codex SDKs start a
  separate coded agent as its own job. Integration Service's MCP connector offers only "Run a Tool" and isn't available
  on standalone Orchestrator. Guardrails cover UiPath agents, GenAI activities and LLM calls routed through the AI Trust
  Layer, not direct provider calls or coding-agent CLIs that use their own keys.

→ [The super CLI](#the-super-cli), [Coding agents: agent-ready packages and projects](#coding-agents-agent-ready-packages-and-projects),
[AI and agents inside automations](#ai-and-agents-inside-automations)

### Security audits and security tooling

UiPath audits platform configuration well but leaves **workflow-execution evidence** thin:

- Orchestrator's documented audit actions cover configuration changes and include no reads, so robots reading assets or
  credentials leave no Orchestrator audit entry.
- What robots did lives in robot logs (at most 31 days in Automation Cloud, with Verbose activity entries capped per
  executor) and, from Robot 2026.10, in activity traces that stay on the UiPath platform for up to 90 days.
- Exports carry no documented integrity protection.
- Data Export, the main route to a SIEM, is an Automation Cloud feature that needs Insights and an organization admin.
- UiPath's Splunkbase add-on is archived, and its Microsoft Sentinel connector manages incidents and documents no log
  ingestion.
- CrowdStrike Falcon is the only documented EDR integration that receives robot job context (December 2026).

On the design-time side, the Workflow Analyzer Security category has three SecureString rules. Other rules restrict
targets, URLs, packages and activities, and the Runtime Analyzer has two rules (UI targets and email recipients).
UiPath documents no SBOM or dependency-vulnerability workflow for automation projects (December 2026).

The roadmap answers with:

- **Evidence:** attributed security events (credential reads, egress, file and process activity, email, code execution,
  AI calls), a tamper-evident audit trail, runtime provenance and observed-entitlement reports.
- **Integration:**
  - Sentinel through the Logs Ingestion API
  - Splunk HEC
  - syslog with CEF and LEEF
  - Windows Event Log/ETW for EDR attribution
  - Elastic
  - OCSF
  - an Orchestrator audit-log forwarder for deployments without Data Export
  - detection content for Sentinel, Splunk, Elastic, Google SecOps and Sigma
- **Control:** a security analyzer rule pack with SARIF output, a runtime Policy Guard, a Guarded Scope, and signed central
  policy.
- **Tools for security teams:** IOC handling, threat and vulnerability intel, evidence queries, identity containment,
  email triage and certificate expiry. This is not a general SOAR.

→ [Security events to any SIEM](#security-events-to-any-siem), [Audit trail and compliance evidence](#audit-trail-and-compliance-evidence),
[Governance: policy guard and analyzer rules](#governance-policy-guard-and-analyzer-rules), [Data protection by default](#data-protection-by-default),
[Security operations activity pack](#security-operations-activity-pack)

### Enterprise software

Integration Service covers SaaS APIs and is now included in Unified and Flex pricing, but it isn't offered for standalone
deployments. No connector for Kafka, RabbitMQ or Azure Service Bus was found (December 2026), and its webhook connector
documents header and JWT authentication but no HMAC signature verification. Official packages leave notable holes:

- SOAP Request works only in Windows-Legacy projects. The newer SOAP Client only replaces migrated SOAP Request
  activities, and neither documents WS-Security.
- The Terminal activities are Windows-only.
- The PDF activities document no form filling, signing or PDF/A output.

The Marketplace packages found for Kafka, RabbitMQ, EDI and FHIR are older Windows-Legacy builds. Meanwhile, regulation is
pulling structured formats into scope. EU e-invoicing mandates roll out between 2026 and 2028, and Swift's MT/MX
coexistence for cross-border payment instructions ended in November 2025.

→ [Message brokers and event-driven automation](#message-brokers-and-event-driven-automation), [APIs, protocols and ERP connectivity](#apis-protocols-and-erp-connectivity),
[Business documents and industry formats](#business-documents-and-industry-formats)

### This repository today

A code review of the three packages found the issues that make up most of the first horizon:

- **Super Initialize can break jobs.** It attaches through private CoreWF members with no error handling, so a Robot
  upgrade could fault every job. An exception in an extension's `AppliesTo` check aborts the workflow. Running Super
  Initialize twice doubles every event.
- **Extension loading should be explicit.** Discovery scans folders for extension assemblies. It should load only
  extensions the project references.
- **Captured data needs a privacy layer.** Argument capture should honour UiPath's Private and `excludedLoggedData`
  settings and never serialize credential types. Sink keys should come from the environment or Orchestrator, not from
  project settings.
- **The App Insights package promises more than it delivers.** The README promises durations the package never sends. It
  has no operation correlation, uses a lossy channel with a flush that can delay job end, and is built on a classic SDK
  that Microsoft retires in March 2027.
- **Release and CI need hardening.** The release pin can pick a prerelease Extensions tag. The release workflow needs
  safer input handling, least-privilege permissions and pinned actions. Tests run only on .NET 6 (out of support) on
  Windows.

## Roadmap at a glance

<!-- GEN:SUMMARY -->
| Epic | Area | Items | Top priority | Starts | Issue |
| --- | --- | --- | --- | --- | --- |
| [Harden the Super runtime](#harden-the-super-runtime) | Foundation | 9 | P0 | Now | [#168](https://github.com/marius-bughiu/super-activities/issues/168) |
| [Extension platform v2](#extension-platform-v2) | Foundation | 15 | P1 | Now | [#169](https://github.com/marius-bughiu/super-activities/issues/169) |
| [Data protection by default](#data-protection-by-default) | Security and compliance | 8 | P0 | Now | [#170](https://github.com/marius-bughiu/super-activities/issues/170) |
| [Application Insights v2](#application-insights-v2) | Observability | 9 | P0 | Now | [#171](https://github.com/marius-bughiu/super-activities/issues/171) |
| [OpenTelemetry for RPA](#opentelemetry-for-rpa) | Observability | 14 | P1 | Now | [#172](https://github.com/marius-bughiu/super-activities/issues/172) |
| [Diagnostics and logging](#diagnostics-and-logging) | Observability | 6 | P1 | Next | [#173](https://github.com/marius-bughiu/super-activities/issues/173) |
| [Security events to any SIEM](#security-events-to-any-siem) | Security operations | 9 | P1 | Next | [#174](https://github.com/marius-bughiu/super-activities/issues/174) |
| [Audit trail and compliance evidence](#audit-trail-and-compliance-evidence) | Security and compliance | 7 | P1 | Next | [#175](https://github.com/marius-bughiu/super-activities/issues/175) |
| [Governance: policy guard and analyzer rules](#governance-policy-guard-and-analyzer-rules) | Security and compliance | 8 | P1 | Next | [#176](https://github.com/marius-bughiu/super-activities/issues/176) |
| [The super CLI](#the-super-cli) | Developer experience | 7 | P1 | Next | [#177](https://github.com/marius-bughiu/super-activities/issues/177) |
| [Coding agents: agent-ready packages and projects](#coding-agents-agent-ready-packages-and-projects) | AI and agents | 8 | P1 | Now | [#178](https://github.com/marius-bughiu/super-activities/issues/178) |
| [AI and agents inside automations](#ai-and-agents-inside-automations) | AI and agents | 9 | P1 | Next | [#179](https://github.com/marius-bughiu/super-activities/issues/179) |
| [Building blocks in M.Super.Activities](#building-blocks-in-msuperactivities) | Building blocks | 5 | P1 | Now | [#180](https://github.com/marius-bughiu/super-activities/issues/180) |
| [Cross-robot coordination and configuration](#cross-robot-coordination-and-configuration) | Building blocks | 5 | P1 | Next | [#181](https://github.com/marius-bughiu/super-activities/issues/181) |
| [Data utilities and testing](#data-utilities-and-testing) | Building blocks | 7 | P1 | Next | [#182](https://github.com/marius-bughiu/super-activities/issues/182) |
| [Message brokers and event-driven automation](#message-brokers-and-event-driven-automation) | Enterprise integration | 4 | P1 | Later | [#183](https://github.com/marius-bughiu/super-activities/issues/183) |
| [APIs, protocols and ERP connectivity](#apis-protocols-and-erp-connectivity) | Enterprise integration | 7 | P1 | Next | [#184](https://github.com/marius-bughiu/super-activities/issues/184) |
| [Business documents and industry formats](#business-documents-and-industry-formats) | Enterprise integration | 5 | P2 | Later | [#185](https://github.com/marius-bughiu/super-activities/issues/185) |
| [Security operations activity pack](#security-operations-activity-pack) | Security operations | 8 | P2 | Later | [#186](https://github.com/marius-bughiu/super-activities/issues/186) |
| [Engineering: CI, release and packaging](#engineering-ci-release-and-packaging) | Engineering | 17 | P0 | Now | [#187](https://github.com/marius-bughiu/super-activities/issues/187) |
<!-- /GEN:SUMMARY -->

### Sequencing

The roadmap uses four horizons to show the order of work.

- **Now** is the foundation.
- **Next** (`horizon:soon`) is the first wave of new capability built on it.
- **Later** needs earlier items or stronger demand.
- **Exploratory** items (`horizon:idea`) start as time-boxed spikes.

None of this is a commitment or a delivery date. Later and Exploratory items are the least settled: they wait for
earlier work, more demand or a spike.

<!-- GEN:HORIZONS -->
| Horizon | Items | P0 | P1 | P2 | P3 | Open issues |
| --- | --- | --- | --- | --- | --- | --- |
| Now: foundation work to do first | 32 | 12 | 19 | 0 | 1 | [filter](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3A%22horizon%3Anow%22) |
| Next: first wave of new capability | 58 | 0 | 37 | 21 | 0 | [filter](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3A%22horizon%3Asoon%22) |
| Later: second wave | 69 | 0 | 1 | 55 | 13 | [filter](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3A%22horizon%3Alater%22) |
| Exploratory: needs a spike or demand signal | 8 | 0 | 0 | 0 | 8 | [filter](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3A%22horizon%3Aidea%22) |

**Now**, in priority order:

- [#136](https://github.com/marius-bughiu/super-activities/issues/136) `AIN-02` AppInsights: fix job-end flush (bounded, non-blocking, correct root detection) (P0, S)
- [#103](https://github.com/marius-bughiu/super-activities/issues/103) `AIN-05` AppInsights: migrate off the classic 2.x SDK and add Entra ID authenticated ingestion (P0, L)
- [#109](https://github.com/marius-bughiu/super-activities/issues/109) `DP-01` Extensions: honour Private and excludedLoggedData and never serialize credential types (P0, M)
- [#84](https://github.com/marius-bughiu/super-activities/issues/84) `ENG-01` Release: Extensions dependency pin can select prerelease or unmerged tags (P0, S)
- [#3](https://github.com/marius-bughiu/super-activities/issues/3) `ENG-02` CI: harden the release workflow (input handling, token permissions, pinned actions) (P0, S)
- [#78](https://github.com/marius-bughiu/super-activities/issues/78) `ENG-03` CI: test matrix for .NET 8/10 on Windows and Linux with UiPath.Workflow contract tests (P0, M)
- [#110](https://github.com/marius-bughiu/super-activities/issues/110) `ENG-15` Security: advisories, deprecation and remediation guidance for shipped 1.0.x packages (P0, S)
- [#134](https://github.com/marius-bughiu/super-activities/issues/134) `FND-01` Extensions: never fault a job when the runtime hook cannot attach (P0, S)
- [#132](https://github.com/marius-bughiu/super-activities/issues/132) `FND-02` Extensions: make attach idempotent per workflow instance (P0, S)
- [#122](https://github.com/marius-bughiu/super-activities/issues/122) `FND-03` Extensions: isolate extension failures so they can never abort a workflow (P0, S)
- [#111](https://github.com/marius-bughiu/super-activities/issues/111) `FND-04` Extensions: replace DLL scanning with explicit, trusted extension registration (P0, M)
- [#101](https://github.com/marius-bughiu/super-activities/issues/101) `FND-06` Extensions: support .NET 8 and .NET 10 robots (Studio and Robot 2026.10) (P0, L)
- [#95](https://github.com/marius-bughiu/super-activities/issues/95) `AIN-01` AppInsights: emit activity durations as documented (P1, S)
- [#102](https://github.com/marius-bughiu/super-activities/issues/102) `AIN-03` AppInsights: prefer connection strings and validate ingestion settings (P1, S)
- [#137](https://github.com/marius-bughiu/super-activities/issues/137) `AIN-09` AppInsights: make Track Event work and warn without Super Initialize (P1, S)
- [#75](https://github.com/marius-bughiu/super-activities/issues/75) `BLD-01` Activities: define a charter and stop shipping the Write Message sample (P1, S)
- [#116](https://github.com/marius-bughiu/super-activities/issues/116) `CAG-01` All packages: ship agent-readable docs (content/docs for .local/docs/packages) (P1, S)
- [#4](https://github.com/marius-bughiu/super-activities/issues/4) `CAG-02` Repo: AGENTS.md and contributor guidance for coding agents (P1, S)
- [#83](https://github.com/marius-bughiu/super-activities/issues/83) `ENG-04` Build: stable ViewModels, new UiPath feed, source mapping, lock files, central versions (P1, M)
- [#6](https://github.com/marius-bughiu/super-activities/issues/6) `ENG-06` Supply chain: Dependabot, CodeQL, dependency review and NuGet audit (P1, S)
- [#5](https://github.com/marius-bughiu/super-activities/issues/5) `ENG-09` Repo: CONTRIBUTING, SECURITY, code of conduct, issue and PR templates (P1, S)
- [#81](https://github.com/marius-bughiu/super-activities/issues/81) `ENG-10` Spike: package naming, nuget.org prefix reservation and UiPath Marketplace readiness (P1, S)
- [#77](https://github.com/marius-bughiu/super-activities/issues/77) `ENG-17` Tests: in-process workflow host with XAML fixtures and golden-event assertions (P1, M)
- [#107](https://github.com/marius-bughiu/super-activities/issues/107) `FND-05` Extensions: fix or remove per-activity attached properties (P1, L)
- [#100](https://github.com/marius-bughiu/super-activities/issues/100) `FND-07` Docs: correct overstated claims and document limitations (P1, S)
- [#118](https://github.com/marius-bughiu/super-activities/issues/118) `FND-08` Extensions: make SUPER-001 check that Super Initialize is first in every entry point (P1, M)
- [#7](https://github.com/marius-bughiu/super-activities/issues/7) `OTL-02` Docs: versioned Super telemetry conventions mapped to UiPath's own export (P1, S)
- [#133](https://github.com/marius-bughiu/super-activities/issues/133) `PLT-01` Extensions: attach through a supported workflow extension instead of reflection (P1, M)
- [#131](https://github.com/marius-bughiu/super-activities/issues/131) `PLT-02` Extensions: expose a per-run context (job, process, machine, trace id) (P1, M)
- [#124](https://github.com/marius-bughiu/super-activities/issues/124) `PLT-03` Extensions: deliver run lifecycle, hierarchy and fault events (P1, M)
- [#96](https://github.com/marius-bughiu/super-activities/issues/96) `PLT-04` Extensions: accurate timestamps, durations and ordering (P1, S)
- [#1](https://github.com/marius-bughiu/super-activities/issues/1) `ENG-08` Tools: fix IconRender culture-sensitive parsing and non-truncating writes (P3, S)
<!-- /GEN:HORIZONS -->

An arrow points from an epic to the epics whose items need it. The diagram shows the
main links, and each issue lists its exact dependencies. New packages follow the
[ENG-10 naming decision](docs/package-identity.md). After the P0 fixes, contributors can work on
most activity packs in parallel with the runtime. The main exceptions are the configuration activities
(COO-04 and COO-05), which expose
the shared resolver, the testing helpers (UTL-03), which build on Super Scope and the flight recorder, and the
broker-to-Orchestrator bridge (MSG-04), which uses the shared Orchestrator client (PLT-15):

```mermaid
flowchart LR
  ENG["ENG · CI, release, packaging"] --> FND["FND · Harden the runtime"]
  FND --> PLT["PLT · Extension platform v2"]
  PLT --> DP["DP · Data protection"]
  PLT --> AIN["AIN · App Insights v2"]
  PLT --> OTL["OTL · OpenTelemetry"]
  PLT --> DIA["DIA · Diagnostics"]
  PLT --> SIEM["SIEM · Security events"]
  PLT --> GOV["GOV · Governance"]
  PLT --> COO["COO · Coordination and config"]
  DP --> SIEM
  DP --> OTL
  DP --> DIA
  SIEM --> AUD["AUD · Audit evidence"]
  SIEM --> GOV
  SIEM --> AGT["AGT · AI in automations"]
  GOV <--> AGT
  AIN --> CLI["CLI · super CLI"]
  DIA --> CLI
  OTL --> CLI
  GOV --> CLI
  CLI --> AUD
  CLI --> CAG["CAG · Agent-ready"]
  DIA --> UTL["UTL · Data utilities"]
  BLD["BLD · Building blocks"] --> COO
  API["API · APIs and protocols"] --> SEC["SEC · SecOps pack"]
  PLT --> MSG["MSG · Messaging"]
  API --> FMT["FMT · Industry formats"]
```

## Package map

**Existing** means the project builds a package in this repository. Check the
[supported releases](SECURITY.md#supported-versions) for publication status.
The remaining proposals use the same [`M.Super.*` family](docs/package-identity.md).
Provider packages use `M.Super.<Feature>.<Provider>.Activities`. The table groups them by feature,
including brokers in MSG-01 to MSG-03 and database drivers in UTL-06.
The dependency column lists direct NuGet references within this family.
The [CLI](docs/cli.md) bundles Core and Abstractions in its tool archive.

<!-- GEN:PACKAGES -->
| Package | Status | Purpose | Depends on | Open issues |
| --- | --- | --- | --- | --- |
| `M.Super.Extensions.Abstractions` | Existing | [Versioned contracts](docs/extension-contracts.md) for observers and sinks, independent of UiPath. | — | [`pkg/extensions-abstractions`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/extensions-abstractions) |
| `M.Super.Extensions.Core` | Existing | [Orchestrator client](docs/orchestrator.md) and outbound HTTP transport for .NET without a workflow engine. | `M.Super.Extensions.Abstractions` | [`pkg/extensions`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/extensions) |
| `M.Super.Extensions` | Existing | Super Initialize, extension discovery and dispatch, SUPER-001, run context, configuration with a [signed policy](docs/signed-policy.md), redaction and sink delivery. | `M.Super.Extensions.Abstractions`, `M.Super.Extensions.Core` | [`pkg/extensions`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/extensions) |
| `M.Super.AppInsights.Activities` | Existing | [One Application Insights transaction per job](docs/app-insights-transactions.md), plus Track Event and a [workbook with queries and alert rules](docs/app-insights-workbook.md). | `M.Super.Extensions` | [`pkg/appinsights`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/appinsights) |
| `M.Super.Activities` | Existing | Dependency-light building blocks missing from UiPath's catalog (resilience, validation, templating). | — | [`pkg/activities`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/activities) |
| `M.Super.Json.Activities` | Existing | Validate JSON Schema, [JSONPath and JMESPath queries, merge, patch, comparison and JSON Lines](docs/json-activities.md). | — | [`pkg/json`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/json) |
| `M.Super.Cli` | Existing | Unreleased [.NET 10 tool](docs/cli.md) for `super verify`, `super inject`, [`super jobs`](docs/orchestrator.md), [`super deps audit`](docs/dependency-audit.md), [`super deps agent-docs`](docs/agent-docs.md), [`super diff`](docs/diff.md), [`super digest`](docs/digest.md), [`super scan`](docs/scan.md), [`super guard`](docs/agent-guard.md), [`super access`](docs/access-report.md), [`super audit verify`](docs/audit-trail.md), [`super policy`](docs/signed-policy.md), and [`super trace` and `super mcp`](docs/trace-command.md) and [`super provenance check`](docs/provenance.md). Planned features include SBOM, secret scanning, SARIF, and evidence and attestations. | — | [`pkg/cli`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/cli) |
| `M.Super.OpenTelemetry.Activities` | Existing | [One OTLP trace per job](docs/opentelemetry.md), connected by [W3C trace context](docs/trace-context.md), with [custom spans, attributes and events](docs/custom-spans.md). [Presets](docs/opentelemetry-backends.md) cover common backends. [Metrics](docs/metrics.md) cover activities, jobs, transactions and your own values. [Log messages](docs/logs.md) are optional. | `M.Super.Extensions` | [`pkg/opentelemetry`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/opentelemetry) |
| `M.Super.Diagnostics.Activities` | Existing | [Flight recorder](docs/flight-recorder.md), [failure snapshots](docs/failure-snapshot.md), [run summaries](docs/run-summary.md) and [capture levels](docs/capture-level.md). Structured logging remains proposed. | `M.Super.Extensions` | [`pkg/diagnostics`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/diagnostics) |
| `M.Super.Sentry.Activities` | Proposed | Sentry error tracking for robot failures. | `M.Super.Extensions` | [`pkg/sentry`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/sentry) |
| `M.Super.Siem.Activities` | Existing | [Security events](docs/security-events.md) in local JSON Lines files, the [Windows event log](docs/event-log.md), [Splunk](docs/splunk.md), [Microsoft Sentinel](docs/sentinel.md) and [syslog](docs/syslog.md) with CEF and LEEF, and a [forwarder](docs/orchestrator-events.md) for the audit and job events of Orchestrator. A sink for Elastic remains proposed. | `M.Super.Extensions` | [`pkg/siem`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/siem) |
| `M.Super.Audit.Activities` | Existing | [Get Job Provenance](docs/job-provenance.md), [Write AI Audit Record](docs/ai-audit-records.md) and the signed [audit trail](docs/audit-trail.md) with [evidence](docs/audit-evidence.md). Evidence packages remain proposed. The [access report](docs/access-report.md) is a command of the CLI. | `M.Super.Extensions` | [`pkg/audit`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/audit) |
| `M.Super.Governance.Activities` | Existing | [Security, package and AI rules](docs/security-rules.md) and [AI usage with budgets](docs/ai-usage.md). Best-practice rules, runtime policy guard, guarded scope and compliance manifest remain proposed. | `M.Super.Extensions` | [`pkg/governance`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/governance) |
| `M.Super.DataProtection.Activities` | Existing | [Redaction, masking, reversible tokens and join keys](docs/data-protection.md), offline. KMS-backed field encryption remains proposed. | `M.Super.Extensions.Abstractions` | [`pkg/data-protection`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/data-protection) |
| `M.Super.SecOps.Activities` | Existing | [Offline IOC toolkit](docs/ioc-toolkit.md) with STIX 2.1 and [certificates that end soon](docs/certificates.md). Threat and vulnerability intel, evidence queries, identity containment, email triage and certificates in vaults and files remain proposed. | — | [`pkg/secops`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/secops) |
| `M.Super.Templates` | Proposed | `dotnet new` templates for activity packages and Super extensions, and Studio process templates with Super preconfigured. | — | [`pkg/templates`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/templates) |
| `M.Super.CodingAgents.Activities` | Existing | [Run Claude Code and Codex](docs/coding-agents.md) headless as workflow steps. Transcripts, other agents and human approval remain proposed. | `M.Super.Extensions` | [`pkg/coding-agents`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/coding-agents) |
| `M.Super.Mcp.Activities` | Existing | [Model Context Protocol client](docs/mcp.md) for stdio and Streamable HTTP servers. A2A remains under evaluation. | `M.Super.Extensions` | [`pkg/mcp`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/mcp) |
| `M.Super.Guardrails.Activities` | Existing | [Offline guardrails](docs/guardrails.md) for prompt injection, untrusted text, output policy and markup. | `M.Super.Extensions` | [`pkg/guardrails`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/guardrails) |
| `M.Super.Llm.Activities` | Proposed | Provider-native LLM features (structured output, tool use, caching, batches); exploratory. | — | [`pkg/llm`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/llm) |
| `M.Super.Coordination.Activities` | Existing | [Locks, semaphores and single-instance guards](docs/coordination.md) between robots, [idempotency keys](docs/run-once.md) for side effects and [shared rate limits and circuit breakers](docs/resilience.md). | — | [`pkg/coordination`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/coordination) |
| `M.Super.Config.Activities` | Existing | [Load, read and validate typed configuration](docs/configuration-activities.md) and [feature flags](docs/feature-flags.md). Connections to flag services remain proposed. | `M.Super.Extensions`, `M.Super.Json.Activities` | [`pkg/config`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/config) |
| `M.Super.Calendar.Activities` | Existing | [Business-day arithmetic, holidays, business hours, SLA deadlines and cron times](docs/business-calendar.md). | — | [`pkg/calendar`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/calendar) |
| `M.Super.Testing.Activities` | Existing | [Test helpers](docs/testing-activities.md): table comparison, snapshots, fault injection and checks of a flight recording. | `M.Super.Extensions`, `M.Super.Json.Activities` | [`pkg/testing`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/testing) |
| `M.Super.Data.Activities` | Existing | [Parquet, Avro, YAML and CSV files](docs/data-files.md). ADO.NET provider plug-ins for UiPath Database activities remain proposed. There are no plans for [SQL over local files](docs/duckdb.md). | — | [`pkg/data`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/data) |
| `M.Super.Messaging.Activities` | Existing | [Broker-neutral activities](docs/messaging.md) that publish, receive and settle messages. A broker-to-Orchestrator bridge remains proposed. | — | [`pkg/messaging`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/messaging) |
| `M.Super.Messaging.Kafka.Activities` | Existing | Kafka connection with ordered offset commits and a [native client](docs/kafka-client.md). | `M.Super.Messaging.Activities` | [`pkg/messaging`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/messaging) |
| `M.Super.Messaging.RabbitMQ.Activities` | Existing | RabbitMQ connection with publisher confirms and dead-letter reasons. | `M.Super.Messaging.Activities` | [`pkg/messaging`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/messaging) |
| `M.Super.Messaging.ServiceBus.Activities` | Existing | Azure Service Bus connection with lock renewal. | `M.Super.Messaging.Activities` | [`pkg/messaging`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/messaging) |
| `M.Super.Http.Activities` | Existing | [OAuth 2.0 token acquisition and caching](docs/oauth.md), [GraphQL requests](docs/graphql.md), [JWT, AWS request signing and webhook verification](docs/signing.md). SOAP/WS-Security remains proposed. | `M.Super.Extensions` | [`pkg/http`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/http) |
| `M.Super.OData.Activities` | Proposed | OData v2/v4 client for SAP Gateway and S/4HANA and for Dynamics 365 Finance and Operations, with SAP CSRF handling and $batch. | — | [`pkg/odata`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/odata) |
| `M.Super.Sap.Activities` | Proposed | IDoc and tRFC on a customer-supplied SAP NCo. | — | [`pkg/sap`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/sap) |
| `M.Super.Terminal.Activities` | Proposed | Cross-platform headless TN3270/TN5250 client; exploratory. | — | [`pkg/terminal`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/terminal) |
| `M.Super.EInvoicing.Activities` | Proposed | EN 16931 e-invoices: XRechnung, ZUGFeRD/Factur-X and Peppol BIS. | — | [`pkg/einvoicing`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/einvoicing) |
| `M.Super.Banking.Activities` | Existing | [Bank statements in camt, MT940 and BAI2, SEPA pain.001 and pain.002](docs/bank-files.md). MT942, NACHA and pain.001 for payments outside SEPA remain proposed. | — | [`pkg/banking`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/banking) |
| `M.Super.Edi.Activities` | Existing | [X12 and EDIFACT parse, build, split and acknowledgments](docs/edi.md) with maps of the user. | — | [`pkg/edi`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/edi) |
| `M.Super.Healthcare.Activities` | Proposed | HL7 v2 over MLLP and FHIR R4. | — | [`pkg/healthcare`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/healthcare) |
| `M.Super.Documents.Activities` | Proposed | DOCX templating and PDF finishing (forms, stamping, CMS signatures, PDF/A). | — | [`pkg/documents`](https://github.com/marius-bughiu/super-activities/issues?q=is%3Aissue%20is%3Aopen%20label%3Apkg/documents) |
<!-- /GEN:PACKAGES -->

## Epics

### Harden the Super runtime

<!-- GEN:EPIC:FND -->
Make `Super Initialize` safe to put in every production workflow. Attaching Super must never fault, abort or duplicate a job, and any degradation must be visible rather than silent. Only extensions the project explicitly depends on may load, and the packages must run on the Robot lines customers use in 2027 (.NET 6, .NET 8 and .NET 10), with documentation that claims only what is tested and a [security review pack](docs/security/README.md) that customers can give their reviewers.

Tracking issue: [#168](https://github.com/marius-bughiu/super-activities/issues/168)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `FND-01` | Extensions: never fault a job when the runtime hook cannot attach | Extensions | P0 | Now | S | [#134](https://github.com/marius-bughiu/super-activities/issues/134) |
| `FND-02` | Extensions: make attach idempotent per workflow instance | Extensions | P0 | Now | S | [#132](https://github.com/marius-bughiu/super-activities/issues/132) |
| `FND-03` | Extensions: isolate extension failures so they can never abort a workflow | Extensions | P0 | Now | S | [#122](https://github.com/marius-bughiu/super-activities/issues/122) |
| `FND-04` | Extensions: replace DLL scanning with explicit, trusted extension registration | Extensions | P0 | Now | M | [#111](https://github.com/marius-bughiu/super-activities/issues/111) |
| `FND-06` | Extensions: support .NET 8 and .NET 10 robots (Studio and Robot 2026.10) | Extensions | P0 | Now | L | [#101](https://github.com/marius-bughiu/super-activities/issues/101) |
| `FND-05` | Extensions: fix or remove per-activity attached properties | Extensions | P1 | Now | L | [#107](https://github.com/marius-bughiu/super-activities/issues/107) |
| `FND-07` | Docs: correct overstated claims and document limitations | Extensions | P1 | Now | S | [#100](https://github.com/marius-bughiu/super-activities/issues/100) |
| `FND-08` | Extensions: make SUPER-001 check that Super Initialize is first in every entry point | Extensions | P1 | Now | M | [#118](https://github.com/marius-bughiu/super-activities/issues/118) |
| `FND-09` | Docs: threat model and security review pack for each Super package | Extensions | P1 | Next | S | [#99](https://github.com/marius-bughiu/super-activities/issues/99) |
<!-- /GEN:EPIC:FND -->

### Extension platform v2

<!-- GEN:EPIC:PLT -->
Give extension and sink authors a supported, documented API that does not depend on private CoreWF fields. Super attaches through a workflow extension, gives each run a context object, delivers lifecycle and fault events with real timestamps, and hands export to an asynchronous, bounded pipeline. Configuration comes from one resolver fed by the environment and Orchestrator rather than the package, every sink and tool shares one outbound HTTP setup and one Orchestrator API client, volume is controllable, and a scope activity covers what tracking cannot (veto, precise timing). Coverage extends to persistence, isolated invokes and coded workflows, and the contract ships in a small, versioned Abstractions package.

Tracking issue: [#169](https://github.com/marius-bughiu/super-activities/issues/169)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `PLT-01` | Extensions: attach through a supported workflow extension instead of reflection | Extensions | P1 | Now | M | [#133](https://github.com/marius-bughiu/super-activities/issues/133) |
| `PLT-02` | Extensions: expose a per-run context (job, process, machine, trace id) | Extensions | P1 | Now | M | [#131](https://github.com/marius-bughiu/super-activities/issues/131) |
| `PLT-03` | Extensions: deliver run lifecycle, hierarchy and fault events | Extensions | P1 | Now | M | [#124](https://github.com/marius-bughiu/super-activities/issues/124) |
| `PLT-04` | Extensions: accurate timestamps, durations and ordering | Extensions | P1 | Now | S | [#96](https://github.com/marius-bughiu/super-activities/issues/96) |
| `PLT-05` | Extensions: asynchronous, bounded delivery pipeline shared by all sinks | Extensions | P1 | Next | L | [#123](https://github.com/marius-bughiu/super-activities/issues/123) |
| `PLT-07` | Extensions: secret-safe, per-environment configuration for extensions and sinks | Extensions | P1 | Next | M | [#126](https://github.com/marius-bughiu/super-activities/issues/126) |
| `PLT-08` | Extensions: volume control with activity filters, telemetry levels and tail sampling | Extensions | P1 | Next | M | [#106](https://github.com/marius-bughiu/super-activities/issues/106) |
| `PLT-09` | Extensions: keep coverage across persistence, isolated invokes and child executors | Extensions | P1 | Next | L | [#94](https://github.com/marius-bughiu/super-activities/issues/94) |
| `PLT-11` | Extensions: Super Scope, an interception primitive for pre-execution policies | Extensions | P1 | Next | M | [#121](https://github.com/marius-bughiu/super-activities/issues/121) |
| `PLT-12` | Extensions: publish M.Super.Extensions.Abstractions with a versioned extension API | Abstractions, Extensions | P1 | Next | M | [#125](https://github.com/marius-bughiu/super-activities/issues/125) |
| `PLT-13` | Extensions: self-diagnostics and a Get Super Status activity | Extensions | P1 | Next | S | [#87](https://github.com/marius-bughiu/super-activities/issues/87) |
| `PLT-14` | Extensions: shared outbound HTTP settings for all sinks (proxy, custom CA, mTLS) | Extensions | P1 | Next | M | [#91](https://github.com/marius-bughiu/super-activities/issues/91) |
| `PLT-15` | Extensions: shared Orchestrator API client for Super tools and activities | Extensions, CLI | P1 | Next | M | [#130](https://github.com/marius-bughiu/super-activities/issues/130) |
| `PLT-10` | Extensions: Super for coded workflows (C#) | Extensions | P2 | Next | M | [#117](https://github.com/marius-bughiu/super-activities/issues/117) |
| `PLT-06` | Extensions: durable, encrypted outbox for offline robots | Extensions | P2 | Later | M | [#97](https://github.com/marius-bughiu/super-activities/issues/97) |
<!-- /GEN:EPIC:PLT -->

### Data protection by default

<!-- GEN:EPIC:DP -->
Nothing a Super extension exports may leak credentials or regulated data. Redaction runs inside the framework before any extension or sink sees a value, honours UiPath's `excludedLoggedData` contract and, where the runtime exposes it, the `Private` flag, and defaults to capturing nothing sensitive. Workflows also get offline activities for redaction, tokenization and customer-managed-key encryption, with spikes on data-subject requests and on dynamic secrets and PAM check-out. The [cryptography inventory](docs/security/cryptography.md) lists every primitive Super uses. Each comes from the platform's own implementations unless a decision record allows an exception. A CI job runs the test suites with the Windows FIPS policy enabled.

Tracking issue: [#170](https://github.com/marius-bughiu/super-activities/issues/170)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `DP-01` | Extensions: honour Private and excludedLoggedData and never serialize credential types | Extensions | P0 | Now | M | [#109](https://github.com/marius-bughiu/super-activities/issues/109) |
| `DP-02` | Extensions: redaction and pseudonymisation pipeline in front of every sink | Extensions | P1 | Next | M | [#108](https://github.com/marius-bughiu/super-activities/issues/108) |
| `DP-08` | Extensions: cryptography inventory and Windows FIPS-policy validation | Extensions | P2 | Next | S | [#55](https://github.com/marius-bughiu/super-activities/issues/55) |
| `DP-03` | Extensions: mask secret values before they reach Super's sinks | Extensions | P2 | Later | M | [#18](https://github.com/marius-bughiu/super-activities/issues/18) |
| `DP-04` | DataProtection: Redact Text, Mask Value and Tokenize activities | DataProtection | P2 | Later | M | [#57](https://github.com/marius-bughiu/super-activities/issues/57) |
| `DP-05` | DataProtection: field-level envelope encryption with customer-managed KMS keys | DataProtection | P2 | Later | L | [#56](https://github.com/marius-bughiu/super-activities/issues/56) |
| `DP-06` | Spike: data-subject lineage, DSAR export and crypto-shredding for automation records | DataProtection | P3 | Exploratory | L | [#58](https://github.com/marius-bughiu/super-activities/issues/58) |
| `DP-07` | Spike: dynamic secrets and PAM check-out with revocation at job end | DataProtection | P3 | Exploratory | M | [#135](https://github.com/marius-bughiu/super-activities/issues/135) |
<!-- /GEN:EPIC:DP -->

### Application Insights v2

<!-- GEN:EPIC:AIN -->
Turn `M.Super.AppInsights.Activities` from a proof of concept into a monitor teams can run in production. The data must be honest and complete (durations, faults, job context) and modelled so that a job is one App Insights transaction: the job as a request, activities as dependencies, faults as exceptions. Delivery must stay within a bounded budget with visible failures, ingestion must support connection strings with regional endpoints and Microsoft Entra ID, and the package must leave the classic 2.x SDK before Microsoft retires it on 2027-03-31. That migration ({{#AIN-05}}) comes first, because its SDK choice decides how the correlated model and any new activities are built.

Tracking issue: [#171](https://github.com/marius-bughiu/super-activities/issues/171)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `AIN-02` | AppInsights: fix job-end flush (bounded, non-blocking, correct root detection) | AppInsights | P0 | Now | S | [#136](https://github.com/marius-bughiu/super-activities/issues/136) |
| `AIN-05` | AppInsights: migrate off the classic 2.x SDK and add Entra ID authenticated ingestion | AppInsights | P0 | Now | L | [#103](https://github.com/marius-bughiu/super-activities/issues/103) |
| `AIN-01` | AppInsights: emit activity durations as documented | AppInsights | P1 | Now | S | [#95](https://github.com/marius-bughiu/super-activities/issues/95) |
| `AIN-03` | AppInsights: prefer connection strings and validate ingestion settings | AppInsights | P1 | Now | S | [#102](https://github.com/marius-bughiu/super-activities/issues/102) |
| `AIN-09` | AppInsights: make Track Event work and warn without Super Initialize | AppInsights | P1 | Now | S | [#137](https://github.com/marius-bughiu/super-activities/issues/137) |
| `AIN-04` | AppInsights: job as request, activities as dependencies, faults as exceptions | AppInsights | P1 | Next | M | [#8](https://github.com/marius-bughiu/super-activities/issues/8) |
| `AIN-07` | AppInsights: sampling, filtering and visible truncation | AppInsights | P2 | Next | S | [#104](https://github.com/marius-bughiu/super-activities/issues/104) |
| `AIN-06` | AppInsights: metric, exception, message, dependency, flush and operation-scope activities | AppInsights | P2 | Later | M | [#15](https://github.com/marius-bughiu/super-activities/issues/15) |
| `AIN-08` | AppInsights: workbook, KQL query pack and alert templates | AppInsights | P2 | Later | M | [#9](https://github.com/marius-bughiu/super-activities/issues/9) |
<!-- /GEN:EPIC:AIN -->

### OpenTelemetry for RPA

<!-- GEN:EPIC:OTL -->
`M.Super.OpenTelemetry.Activities` turns each robot job into [one OpenTelemetry trace](docs/opentelemetry.md), with a span per activity in the workflow instance where Super Initialize runs, and sends it over OTLP to a collector or to the backend the customer already runs, with [presets](docs/opentelemetry-backends.md) for common ones. The attribute names follow [versioned conventions](docs/telemetry/1.2.0.md) so dashboards and joins stay stable. It also sends [activity, job and transaction metrics](docs/metrics.md) and, if asked, [log messages](docs/logs.md). Further proposals carry W3C trace context across jobs, queue items and HTTP calls. Everything must work on standalone Orchestrator, Automation Suite and air-gapped sites, with data going only where the customer points it.

Tracking issue: [#172](https://github.com/marius-bughiu/super-activities/issues/172)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `OTL-02` | Docs: versioned Super telemetry conventions mapped to UiPath's own export | OpenTelemetry | P1 | Now | S | [#7](https://github.com/marius-bughiu/super-activities/issues/7) |
| `OTL-01` | OpenTelemetry: tracing sink with a job root span and activity spans over OTLP | OpenTelemetry | P1 | Next | L | [#92](https://github.com/marius-bughiu/super-activities/issues/92) |
| `OTL-03` | OpenTelemetry: W3C trace-context propagation across jobs, queue items and HTTP calls | OpenTelemetry | P1 | Next | M | [#93](https://github.com/marius-bughiu/super-activities/issues/93) |
| `OTL-04` | OpenTelemetry: Start Span, Add Span Attributes, Add Span Event, Record Exception | OpenTelemetry | P2 | Next | S | [#12](https://github.com/marius-bughiu/super-activities/issues/12) |
| `OTL-05` | OpenTelemetry: activity and transaction metrics with a Record Metric activity | OpenTelemetry | P2 | Next | M | [#14](https://github.com/marius-bughiu/super-activities/issues/14) |
| `OTL-06` | OpenTelemetry: vendor presets for common OTLP backends | OpenTelemetry | P2 | Next | S | [#13](https://github.com/marius-bughiu/super-activities/issues/13) |
| `OTL-07` | OpenTelemetry: correlate Log Message output with traces | OpenTelemetry | P2 | Later | S | [#138](https://github.com/marius-bughiu/super-activities/issues/138) |
| `OTL-08` | OpenTelemetry: semantic enrichers for HTTP, UI Automation, database and GenAI activities | OpenTelemetry | P2 | Later | M | [#26](https://github.com/marius-bughiu/super-activities/issues/26) |
| `OTL-09` | OpenTelemetry: business milestones and KPI attributes | OpenTelemetry, Extensions | P2 | Later | M | [#16](https://github.com/marius-bughiu/super-activities/issues/16) |
| `OTL-10` | Docs: Grafana, Datadog and Prometheus dashboards, SLOs and alert templates | OpenTelemetry | P2 | Later | M | [#139](https://github.com/marius-bughiu/super-activities/issues/139) |
| `OTL-11` | Docs: local telemetry stack for Studio debug runs | OpenTelemetry | P3 | Later | S | [#140](https://github.com/marius-bughiu/super-activities/issues/140) |
| `OTL-13` | OpenTelemetry: robot host health and usage attribution signals | OpenTelemetry | P3 | Later | S | [#27](https://github.com/marius-bughiu/super-activities/issues/27) |
| `OTL-14` | Sentry: sink for robot error tracking | Sentry | P3 | Later | M | [#89](https://github.com/marius-bughiu/super-activities/issues/89) |
| `OTL-12` | Spike: join Super traces with UiPath platform traces (Maestro and agents) | OpenTelemetry | P3 | Exploratory | S | [#141](https://github.com/marius-bughiu/super-activities/issues/141) |
<!-- /GEN:EPIC:OTL -->

### Diagnostics and logging

<!-- GEN:EPIC:DIA -->
`M.Super.Diagnostics.Activities` helps people and coding agents investigate workflow failures. Its [flight recorder](docs/flight-recorder.md) keeps recent activity transitions in memory and writes them on failure or on request. [Failure snapshots](docs/failure-snapshot.md) describe a failed job for people and agents. A [run summary](docs/run-summary.md) reports exact counts for each job. [Capture levels](docs/capture-level.md) change per process or scope without switching robots to Verbose. A further proposal is context fields with structured logging. Everything runs robot-side, works on standalone and air-gapped deployments, and writes only to destinations the customer configures.

Tracking issue: [#173](https://github.com/marius-bughiu/super-activities/issues/173)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `DIA-01` | Diagnostics: flight recorder of recent activity transitions, flushed on failure | Diagnostics | P1 | Next | M | [#34](https://github.com/marius-bughiu/super-activities/issues/34) |
| `DIA-02` | Diagnostics: agent-readable failure snapshot | Diagnostics | P1 | Next | M | [#38](https://github.com/marius-bughiu/super-activities/issues/38) |
| `DIA-03` | Diagnostics: per-process capture-level overrides and a Set Capture Level scope | Diagnostics | P2 | Next | S | [#105](https://github.com/marius-bughiu/super-activities/issues/105) |
| `DIA-05` | Diagnostics: run summary record and Get Run Summary activity | Diagnostics | P2 | Next | S | [#86](https://github.com/marius-bughiu/super-activities/issues/86) |
| `DIA-04` | Diagnostics: context fields, Log Scope and structured logging | Diagnostics | P2 | Later | L | [#17](https://github.com/marius-bughiu/super-activities/issues/17) |
| `DIA-06` | Diagnostics: opt-in screenshot on fault | Diagnostics | P3 | Later | S | [#88](https://github.com/marius-bughiu/super-activities/issues/88) |
<!-- /GEN:EPIC:DIA -->

### Security events to any SIEM

<!-- GEN:EPIC:SIEM -->
`M.Super.Siem.Activities` records [per-job, attributed security events](docs/security-events.md) in one documented, [versioned envelope](docs/telemetry/security/1.2.0.md) and writes them to local JSON Lines files, the [Windows event log and ETW](docs/event-log.md) and standard output on Linux. It can send them to [Splunk](docs/splunk.md), [Microsoft Sentinel](docs/sentinel.md) and a [syslog receiver](docs/syslog.md) with CEF or LEEF, the main path for on-premises and air-gapped sites. The further items deliver them to the SIEM or agent that a SOC team already runs: Elastic, EDR and log agents, and OCSF data lakes. The same envelope carries Super's audit ({{#AUD-01}}) and AI ({{#AGT-04}}) records. A [forwarder with a checkpoint](docs/orchestrator-events.md) adds the audit logs and job events of Orchestrator where Data Export is not available. Robot-side capture and the on-premises sinks must work on standalone Orchestrator, Automation Suite, Public Sector and air-gapped sites, with sink secrets kept out of published packages.

Tracking issue: [#174](https://github.com/marius-bughiu/super-activities/issues/174)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `SIEM-01` | SIEM: security event extension with normalized, attributed events | SIEM | P1 | Next | L | [#63](https://github.com/marius-bughiu/super-activities/issues/63) |
| `SIEM-02` | SIEM: Microsoft Sentinel sink via the Azure Monitor Logs Ingestion API | SIEM | P1 | Next | M | [#19](https://github.com/marius-bughiu/super-activities/issues/19) |
| `SIEM-03` | SIEM: Splunk HEC sink | SIEM | P1 | Next | M | [#23](https://github.com/marius-bughiu/super-activities/issues/23) |
| `SIEM-05` | SIEM: Windows Event Log/ETW emitter for EDR job attribution (stdout on Linux) | SIEM | P1 | Next | S | [#142](https://github.com/marius-bughiu/super-activities/issues/142) |
| `SIEM-07` | SIEM: Orchestrator audit-log and job-event forwarder for deployments without Data Export | SIEM | P1 | Next | M | [#20](https://github.com/marius-bughiu/super-activities/issues/20) |
| `SIEM-04` | SIEM: syslog (RFC 5424 over TCP/TLS) with CEF and LEEF encoders | SIEM | P2 | Next | M | [#90](https://github.com/marius-bughiu/super-activities/issues/90) |
| `SIEM-06` | SIEM: Elastic (ECS) and generic HTTP log sinks (Datadog, Sumo Logic, LogScale) | SIEM | P2 | Later | M | [#24](https://github.com/marius-bughiu/super-activities/issues/24) |
| `SIEM-08` | Docs: detection rules and parsers for Sentinel, Splunk, Elastic, Google SecOps and Sigma | SIEM | P2 | Later | L | [#22](https://github.com/marius-bughiu/super-activities/issues/22) |
| `SIEM-09` | SIEM: OCSF 1.3 output, Amazon Security Lake custom source and Google SecOps UDM | SIEM | P3 | Later | L | [#143](https://github.com/marius-bughiu/super-activities/issues/143) |
<!-- /GEN:EPIC:SIEM -->

### Audit trail and compliance evidence

<!-- GEN:EPIC:AUD -->
Give internal audit, SOX ITGC and GxP reviewers verifiable evidence of what each process version did and how it reached production: tamper-evident per-job records signed outside the robot process, explicit evidence steps for controls, runtime and build provenance reconciled with deployments, observed entitlements, robot-host self-checks, and a collector for Orchestrator configuration evidence. Evidence lands in customer-controlled immutable storage and can be verified offline, on any deployment model.

Tracking issue: [#175](https://github.com/marius-bughiu/super-activities/issues/175)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `AUD-03` | Audit: per-job runtime provenance (packages, assemblies, robot version) | Audit | P1 | Next | S | [#112](https://github.com/marius-bughiu/super-activities/issues/112) |
| `AUD-01` | Audit: tamper-evident audit trail with hash-chained, signed job records | Audit, CLI | P2 | Next | L | [#59](https://github.com/marius-bughiu/super-activities/issues/59) |
| `AUD-02` | Audit: Seal Evidence and Attach Evidence File activities | Audit, CLI | P2 | Later | M | [#144](https://github.com/marius-bughiu/super-activities/issues/144) |
| `AUD-04` | Audit: observed-entitlements and integration inventory report | Audit, CLI | P2 | Later | M | [#65](https://github.com/marius-bughiu/super-activities/issues/65) |
| `AUD-05` | CLI: compliance evidence collector (super evidence collect and super mcp evidence tools) | CLI, Audit | P2 | Later | M | [#36](https://github.com/marius-bughiu/super-activities/issues/36) |
| `AUD-06` | Audit: build provenance for automation packages and deployment reconciliation | Audit, CLI | P2 | Later | M | [#35](https://github.com/marius-bughiu/super-activities/issues/35) |
| `AUD-07` | Audit: robot host security self-check emitted as security events | Audit, CLI | P2 | Later | M | [#98](https://github.com/marius-bughiu/super-activities/issues/98) |
<!-- /GEN:EPIC:AUD -->

### Governance: policy guard and analyzer rules

<!-- GEN:EPIC:GOV -->
Let security and CoE teams define and enforce what automations may contain and do, for workflows written by people and by coding agents. `M.Super.Governance.Activities` provides [security analyzer rules](docs/security-rules.md) and [AI budgets](docs/ai-usage.md), and Extensions provides [coverage rules](docs/governance.md) that stop Super-based controls from silently going dark, and applies a [signed policy](docs/signed-policy.md) of the operator to every job. Further proposals include best-practice rules, a runtime Policy Guard with monitor and enforce modes and a Guarded Scope for prevention.

Tracking issue: [#176](https://github.com/marius-bughiu/super-activities/issues/176)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `GOV-01` | Governance: security Workflow Analyzer rule pack (SUPER-SEC-*) | Governance | P1 | Next | M | [#68](https://github.com/marius-bughiu/super-activities/issues/68) |
| `GOV-02` | Governance: Super coverage and telemetry hygiene rules (SUPER-002 and up) | Extensions, Governance | P1 | Next | S | [#21](https://github.com/marius-bughiu/super-activities/issues/21) |
| `GOV-03` | Governance: runtime Policy Guard for egress, processes, files, email and AI use | Governance | P2 | Later | L | [#47](https://github.com/marius-bughiu/super-activities/issues/47) |
| `GOV-04` | Governance: Guarded Scope that blocks disallowed activities before they run | Governance | P2 | Later | M | [#25](https://github.com/marius-bughiu/super-activities/issues/25) |
| `GOV-05` | Governance: signed, centrally managed Super policy (policy-as-code) | Extensions, CLI | P2 | Later | M | [#49](https://github.com/marius-bughiu/super-activities/issues/49) |
| `GOV-06` | Governance: shadow-AI detection outside the AI Trust Layer | Governance | P2 | Later | M | [#45](https://github.com/marius-bughiu/super-activities/issues/45) |
| `GOV-07` | Governance: compliance manifest with declared-vs-observed reconciliation (SUPER-GOV-*) | Governance, CLI | P3 | Later | M | [#64](https://github.com/marius-bughiu/super-activities/issues/64) |
| `GOV-08` | Governance: best-practice rule pack (SUPER-RES, SUPER-LOG, SUPER-CFG, SUPER-INT) | Governance | P3 | Later | S | [#71](https://github.com/marius-bughiu/super-activities/issues/71) |
<!-- /GEN:EPIC:GOV -->

### The super CLI

<!-- GEN:EPIC:CLI -->
Ship `super`, a cross-platform .NET tool that runs on Windows, Linux and macOS CI runners without Studio. It rolls Super out across many projects and gates CI, reviews XAML changes as text, produces SBOMs, dependency audits and SARIF, inventories processes and packages across an estate, and fetches a failed job's activity trace for people and coding agents. All subcommands share one project and XAML model, so findings point to a file, line and activity IdRef wherever sources are available.

Tracking issue: [#177](https://github.com/marius-bughiu/super-activities/issues/177)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `CLI-01` | CLI: super inject and super verify to roll Super out across many projects | CLI | P1 | Next | L | [#119](https://github.com/marius-bughiu/super-activities/issues/119) |
| `CLI-02` | CLI: super sbom for automation projects and packages (CycloneDX and SPDX) | CLI | P1 | Next | M | [#113](https://github.com/marius-bughiu/super-activities/issues/113) |
| `CLI-04` | CLI: SARIF output for Workflow Analyzer results and a code-scanning action | CLI | P1 | Next | S | [#66](https://github.com/marius-bughiu/super-activities/issues/66) |
| `CLI-03` | CLI: super deps audit for vulnerabilities, licences, signatures and feed policy | CLI, Governance | P2 | Next | M | [#114](https://github.com/marius-bughiu/super-activities/issues/114) |
| `CLI-05` | CLI: super diff and super digest for semantic XAML review | CLI | P2 | Later | M | [#60](https://github.com/marius-bughiu/super-activities/issues/60) |
| `CLI-06` | CLI: super trace for job traces and failure snapshots, plus the read-only super mcp server | CLI | P2 | Later | M | [#37](https://github.com/marius-bughiu/super-activities/issues/37) |
| `CLI-07` | CLI: super scan for an estate-wide inventory of processes and packages | CLI | P2 | Later | M | [#67](https://github.com/marius-bughiu/super-activities/issues/67) |
<!-- /GEN:EPIC:CLI -->

### Coding agents: agent-ready packages and projects

<!-- GEN:EPIC:CAG -->
Make Super easy for coding agents (for example Claude Code, Codex, GitHub Copilot, Gemini CLI or Antigravity CLI, and UiPath Autopilot; the supported set changes often) to adopt, configure and troubleshoot: package docs that Studio copies into `.local/docs`, an AGENTS.md for contributors, installable skills, and `dotnet new` and Studio project templates. Give teams that let agents edit or operate UiPath projects deterministic guardrails: a policy hook for `uip` commands, a provenance convention for agent-authored changes, a hardening guide and a check of the agent-facing docs and skills that dependencies bring.

Tracking issue: [#178](https://github.com/marius-bughiu/super-activities/issues/178)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `CAG-01` | All packages: ship agent-readable docs (content/docs for .local/docs/packages) | Extensions, AppInsights, Activities | P1 | Now | S | [#116](https://github.com/marius-bughiu/super-activities/issues/116) |
| `CAG-02` | Repo: AGENTS.md and contributor guidance for coding agents | Repo | P1 | Now | S | [#4](https://github.com/marius-bughiu/super-activities/issues/4) |
| `CAG-03` | Repo: agent skills for adopting, configuring and troubleshooting Super | Repo | P2 | Next | S | [#145](https://github.com/marius-bughiu/super-activities/issues/145) |
| `CAG-04` | CLI: policy hook and audit trail for coding agents that run uip commands | CLI | P2 | Next | M | [#62](https://github.com/marius-bughiu/super-activities/issues/62) |
| `CAG-05` | Docs: guardrail kit for agent-authored automation changes | CLI | P2 | Later | S | [#61](https://github.com/marius-bughiu/super-activities/issues/61) |
| `CAG-06` | Templates: dotnet new templates for activity packages and Super extensions | Templates | P2 | Later | M | [#10](https://github.com/marius-bughiu/super-activities/issues/10) |
| `CAG-07` | CLI: audit agent-facing docs and skills shipped in dependencies | CLI | P2 | Later | S | [#115](https://github.com/marius-bughiu/super-activities/issues/115) |
| `CAG-08` | Templates: Studio process templates with Super preconfigured | Templates | P2 | Later | S | [#11](https://github.com/marius-bughiu/super-activities/issues/11) |
<!-- /GEN:EPIC:CAG -->

### AI and agents inside automations

<!-- GEN:EPIC:AGT -->
Let automations use coding agents, MCP servers and LLMs with controls security teams can check: a headless coding-agent step governed through guardrails and audit records, an [MCP client](docs/mcp.md) that works on standalone Orchestrator and air-gapped sites, offline guardrails for untrusted text, audit records, budgets and analyzer rules. Stay out of crowded territory (UiPath GenAI activities, agents, MCP servers) unless a spike shows a real gap.

Tracking issue: [#179](https://github.com/marius-bughiu/super-activities/issues/179)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `AGT-02` | Guardrails: activities for untrusted text entering LLM and agent steps | Guardrails | P1 | Next | M | [#28](https://github.com/marius-bughiu/super-activities/issues/28) |
| `AGT-01` | CodingAgents: run coding-agent CLIs headless in a workflow (Claude Code and Codex first) | CodingAgents | P2 | Next | L | [#39](https://github.com/marius-bughiu/super-activities/issues/39) |
| `AGT-03` | MCP: client activities for stdio and Streamable HTTP servers | MCP | P2 | Next | M | [#41](https://github.com/marius-bughiu/super-activities/issues/41) |
| `AGT-04` | Audit: records for AI actions inside automations | Audit, SIEM | P2 | Next | M | [#44](https://github.com/marius-bughiu/super-activities/issues/44) |
| `AGT-06` | Governance: per-job AI usage metering and budgets | Governance | P2 | Later | S | [#46](https://github.com/marius-bughiu/super-activities/issues/46) |
| `AGT-07` | Governance: SUPER-AI-003 to SUPER-AI-007 analyzer rules for AI, agent and MCP risks | Governance | P2 | Later | S | [#40](https://github.com/marius-bughiu/super-activities/issues/40) |
| `AGT-05` | CodingAgents: human approval for agent plans, durable across job suspension | CodingAgents | P3 | Later | M | [#42](https://github.com/marius-bughiu/super-activities/issues/42) |
| `AGT-08` | Spike: provider-native LLM activities (structured output, tool use, caching, batches) | LLM | P3 | Exploratory | L | [#43](https://github.com/marius-bughiu/super-activities/issues/43) |
| `AGT-09` | Spike: A2A client activities for RPA workflows | MCP | P3 | Exploratory | M | [#146](https://github.com/marius-bughiu/super-activities/issues/146) |
<!-- /GEN:EPIC:AGT -->

### Building blocks in M.Super.Activities

<!-- GEN:EPIC:BLD -->
All BLD items follow the [standalone activity charter](docs/activities-charter.md). The first proposals cover resilience, validation and templating. Every activity works in Windows and cross-platform projects, with or without Super Initialize, and avoids UiPath's activity names.

Tracking issue: [#180](https://github.com/marius-bughiu/super-activities/issues/180)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `BLD-01` | Activities: define a charter and stop shipping the Write Message sample | Activities | P1 | Now | S | [#75](https://github.com/marius-bughiu/super-activities/issues/75) |
| `BLD-02` | Activities: Retry With Backoff scope | Activities | P1 | Next | M | [#73](https://github.com/marius-bughiu/super-activities/issues/73) |
| `BLD-03` | Activities: Poll Until (wait for a condition with timeout and backoff) | Activities | P2 | Next | S | [#72](https://github.com/marius-bughiu/super-activities/issues/72) |
| `BLD-04` | Activities: validation for workflow arguments and DataTable schemas | Activities | P2 | Next | S | [#29](https://github.com/marius-bughiu/super-activities/issues/29) |
| `BLD-05` | Activities: deterministic text and HTML templating | Activities | P3 | Later | S | [#149](https://github.com/marius-bughiu/super-activities/issues/149) |
<!-- /GEN:EPIC:BLD -->

### Cross-robot coordination and configuration

<!-- GEN:EPIC:COO -->
Ship two packages for problems every multi-robot estate solves by hand: `M.Super.Coordination.Activities` ([locks, semaphores and single-instance guards](docs/coordination.md), [idempotent side effects](docs/run-once.md) and [shared rate limits and circuit breakers](docs/resilience.md)) and `M.Super.Config.Activities` (layered, typed, validated configuration and feature flags, exposed from Super's shared configuration resolver in {{#PLT-07}}). Both run on standalone Orchestrator, including air-gapped sites, on infrastructure customers already operate (SQL Server, PostgreSQL or Redis; Azure Storage where the cloud is allowed) and do not require Super Initialize.

Tracking issue: [#181](https://github.com/marius-bughiu/super-activities/issues/181)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `COO-01` | Coordination: distributed locks, semaphores and single-instance guards | Coordination | P1 | Next | L | [#69](https://github.com/marius-bughiu/super-activities/issues/69) |
| `COO-04` | Config: layered, typed configuration that fails fast | Config | P1 | Next | M | [#30](https://github.com/marius-bughiu/super-activities/issues/30) |
| `COO-02` | Coordination: Run Once idempotency keys for side effects | Coordination | P2 | Next | M | [#70](https://github.com/marius-bughiu/super-activities/issues/70) |
| `COO-03` | Coordination: shared rate limits and circuit breakers across robots | Coordination | P2 | Later | M | [#74](https://github.com/marius-bughiu/super-activities/issues/74) |
| `COO-05` | Config: feature flags and kill switches (OpenFeature) | Config | P2 | Later | M | [#48](https://github.com/marius-bughiu/super-activities/issues/48) |
<!-- /GEN:EPIC:COO -->

### Data utilities and testing

<!-- GEN:EPIC:UTL -->
Provide focused, separately versioned packages for data and test work that UiPath covers thinly: a JSON toolkit, [business calendars](docs/business-calendar.md), test helpers, [Parquet/Avro/YAML formats](docs/data-files.md) and ADO.NET providers for UiPath's own Database activities, plus a spike on SQL over local files. Each keeps a narrow scope, permissive dependencies and an explicit minimum Robot version, and stays out of crowded areas (Excel, PDF, DataTable and string utilities).

Tracking issue: [#182](https://github.com/marius-bughiu/super-activities/issues/182)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `UTL-07` | JSON: Validate JSON Schema activity and the one shared schema engine | JSON | P1 | Next | M | [#31](https://github.com/marius-bughiu/super-activities/issues/31) |
| `UTL-01` | JSON: JSONPath/JMESPath queries, patch/merge, semantic diff and JSON Lines | JSON | P2 | Later | M | [#32](https://github.com/marius-bughiu/super-activities/issues/32) |
| `UTL-02` | Calendar: business-day arithmetic, holidays, business hours and SLA deadlines | Calendar | P2 | Later | M | [#127](https://github.com/marius-bughiu/super-activities/issues/127) |
| `UTL-03` | Testing: comparisons, golden files, fault injection and an execution recorder | Testing | P2 | Later | M | [#33](https://github.com/marius-bughiu/super-activities/issues/33) |
| `UTL-04` | Data: Parquet, Avro and YAML read/write | Data | P2 | Later | M | [#150](https://github.com/marius-bughiu/super-activities/issues/150) |
| `UTL-06` | Data: ADO.NET providers for UiPath Database activities (PostgreSQL, MySQL, Snowflake) | Data | P2 | Later | M | [#151](https://github.com/marius-bughiu/super-activities/issues/151) |
| `UTL-05` | Spike: SQL over local files with DuckDB ([decided: no activity and no provider](docs/duckdb.md)) | Data | P3 | Exploratory | S | [#152](https://github.com/marius-bughiu/super-activities/issues/152) |
<!-- /GEN:EPIC:UTL -->

### Message brokers and event-driven automation

<!-- GEN:EPIC:MSG -->
The [messaging activities](docs/messaging.md) let unattended robots publish, receive in bounded batches, acknowledge, abandon and dead-letter broker messages. Kafka, RabbitMQ and Azure Service Bus each have a provider package, which isolates native dependencies. The further items add providers for other brokers and a small bridge service that turns broker messages into Orchestrator queue items or jobs. Design for batch-style robot jobs, not long-lived consumers.

Tracking issue: [#183](https://github.com/marius-bughiu/super-activities/issues/183)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `MSG-01` | Messaging: core activities with Kafka, RabbitMQ and Azure Service Bus providers | Messaging | P1 | Later | L | [#128](https://github.com/marius-bughiu/super-activities/issues/128) |
| `MSG-02` | Messaging: AWS (SQS, SNS, EventBridge), Pub/Sub, Event Hubs and MQTT providers | Messaging | P2 | Later | L | [#153](https://github.com/marius-bughiu/super-activities/issues/153) |
| `MSG-04` | Messaging: broker-to-Orchestrator bridge (start jobs and add queue items from events) | Messaging | P2 | Later | L | [#129](https://github.com/marius-bughiu/super-activities/issues/129) |
| `MSG-03` | Messaging: IBM MQ provider on a customer-supplied client | Messaging | P3 | Later | M | [#154](https://github.com/marius-bughiu/super-activities/issues/154) |
<!-- /GEN:EPIC:MSG -->

### APIs, protocols and ERP connectivity

<!-- GEN:EPIC:API -->
`M.Super.Http.Activities` provides [Get OAuth Token and Clear Token Cache](docs/oauth.md) for custom APIs. [Send GraphQL Request](docs/graphql.md) accepts a secure token and can collect a bounded array of nodes. A separate paging activity and DataTable output remain proposed in #157. [Create JWT, Validate JWT, Sign AWS Request and Verify Webhook Signature](docs/signing.md) cover signatures. Further proposals include SOAP with WS-Security, OData for SAP and Dynamics, SAP IDoc and an investigation of headless terminal access.

Tracking issue: [#184](https://github.com/marius-bughiu/super-activities/issues/184)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `API-01` | HTTP: OAuth 2.0 token acquisition and caching for custom REST APIs | HTTP | P1 | Next | M | [#54](https://github.com/marius-bughiu/super-activities/issues/54) |
| `API-02` | HTTP: request signing, JWT and webhook signature verification | HTTP | P2 | Later | M | [#50](https://github.com/marius-bughiu/super-activities/issues/50) |
| `API-03` | HTTP: SOAP calls with WS-Security in Windows and cross-platform projects | HTTP | P2 | Later | L | [#156](https://github.com/marius-bughiu/super-activities/issues/156) |
| `API-05` | OData: v2/v4 client with SAP CSRF handling, $batch and paging | OData | P2 | Later | L | [#51](https://github.com/marius-bughiu/super-activities/issues/51) |
| `API-04` | HTTP: GraphQL client activities | HTTP | P3 | Later | S | [#157](https://github.com/marius-bughiu/super-activities/issues/157) |
| `API-06` | SAP: IDoc send/receive and transactional RFC on a customer-supplied NCo | SAP | P3 | Later | L | [#158](https://github.com/marius-bughiu/super-activities/issues/158) |
| `API-07` | Spike: cross-platform headless TN3270/TN5250 terminal client | Terminal | P3 | Exploratory | M | [#159](https://github.com/marius-bughiu/super-activities/issues/159) |
<!-- /GEN:EPIC:API -->

### Business documents and industry formats

<!-- GEN:EPIC:FMT -->
Standards-based activities, offline wherever the format allows, for structured formats that enterprises exchange every day: EN 16931 e-invoices, bank and payment files, EDI, HL7 v2 and FHIR, and DOCX/PDF documents. Each format lives in its own package so customers install only what they need. Validation comes first: every package ships conformance tests, and dependency and standards licensing is checked before release.

Tracking issue: [#185](https://github.com/marius-bughiu/super-activities/issues/185)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `FMT-01` | EInvoicing: create, read and validate XRechnung, ZUGFeRD/Factur-X and Peppol BIS invoices | EInvoicing | P2 | Later | L | [#147](https://github.com/marius-bughiu/super-activities/issues/147) |
| `FMT-02` | Banking: ISO 20022 camt/pain, MT940, BAI2 and NACHA files | Banking | P2 | Later | M | [#155](https://github.com/marius-bughiu/super-activities/issues/155) |
| `FMT-03` | EDI: X12 and EDIFACT parse, build and acknowledgments | EDI | P2 | Later | M | [#160](https://github.com/marius-bughiu/super-activities/issues/160) |
| `FMT-04` | Healthcare: HL7 v2 with MLLP and a FHIR R4 client (including bulk export) | Healthcare | P2 | Later | L | [#52](https://github.com/marius-bughiu/super-activities/issues/52) |
| `FMT-05` | Documents: DOCX templating and PDF finishing (forms, stamping, signing, PDF/A) | Documents | P2 | Later | L | [#148](https://github.com/marius-bughiu/super-activities/issues/148) |
<!-- /GEN:EPIC:FMT -->

### Security operations activity pack

<!-- GEN:EPIC:SEC -->
Ship `M.Super.SecOps.Activities` for security teams that automate evidence collection and triage on UiPath: [offline IOC handling](docs/ioc-toolkit.md), threat and vulnerability intelligence, read-only evidence queries in their SIEM/XDR, identity containment, email triage and certificate hygiene. Everything works on standalone Orchestrator with credentials from assets, offline features need no network, and every write action carries guardrails. The pack stays on evidence and safe actions; it is not a general SOAR.

Tracking issue: [#186](https://github.com/marius-bughiu/super-activities/issues/186)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `SEC-01` | SecOps: offline IOC toolkit (extract, defang, refang, STIX 2.1) | SecOps | P2 | Later | S | [#163](https://github.com/marius-bughiu/super-activities/issues/163) |
| `SEC-02` | SecOps: evidence queries (Splunk search, Log Analytics KQL, Defender Advanced Hunting) | SecOps | P2 | Later | M | [#53](https://github.com/marius-bughiu/super-activities/issues/53) |
| `SEC-03` | SecOps: threat-intel enrichment with normalized verdicts, caching and quotas | SecOps | P2 | Later | M | [#161](https://github.com/marius-bughiu/super-activities/issues/161) |
| `SEC-04` | SecOps: vulnerability intelligence (CVE, CISA KEV, EPSS) | SecOps | P2 | Later | S | [#164](https://github.com/marius-bughiu/super-activities/issues/164) |
| `SEC-05` | SecOps: identity containment for Entra ID and Okta (sessions, risk, MFA, restore) | SecOps | P2 | Later | M | [#165](https://github.com/marius-bughiu/super-activities/issues/165) |
| `SEC-06` | SecOps: inbound email security gate for phishing triage | SecOps | P2 | Later | M | [#162](https://github.com/marius-bughiu/super-activities/issues/162) |
| `SEC-07` | SecOps: certificate discovery and expiry tracking | SecOps | P2 | Later | S | [#166](https://github.com/marius-bughiu/super-activities/issues/166) |
| `SEC-08` | Spike: vendor-neutral EDR response actions with safety rails | SecOps | P3 | Exploratory | M | [#167](https://github.com/marius-bughiu/super-activities/issues/167) |
<!-- /GEN:EPIC:SEC -->

### Engineering: CI, release and packaging

<!-- GEN:EPIC:ENG -->
Make releases correct and safe, handle fixes to shipped versions with advisories and deprecations, test on the runtimes and hosts customers actually run, and bring package quality, supply-chain evidence and contributor infrastructure up to what enterprise security reviews and UiPath Marketplace certification check. Do it before the package count grows: every gap here is repeated for each new sibling package.

Tracking issue: [#187](https://github.com/marius-bughiu/super-activities/issues/187)

| ID | Item | Package | Priority | Horizon | Size | Issue |
| --- | --- | --- | --- | --- | --- | --- |
| `ENG-01` | Release: Extensions dependency pin can select prerelease or unmerged tags | Repo | P0 | Now | S | [#84](https://github.com/marius-bughiu/super-activities/issues/84) |
| `ENG-02` | CI: harden the release workflow (input handling, token permissions, pinned actions) | Repo | P0 | Now | S | [#3](https://github.com/marius-bughiu/super-activities/issues/3) |
| `ENG-03` | CI: test matrix for .NET 8/10 on Windows and Linux with UiPath.Workflow contract tests | Repo | P0 | Now | M | [#78](https://github.com/marius-bughiu/super-activities/issues/78) |
| `ENG-15` | Security: advisories, deprecation and remediation guidance for shipped 1.0.x packages | Repo | P0 | Now | S | [#110](https://github.com/marius-bughiu/super-activities/issues/110) |
| `ENG-04` | Build: stable ViewModels, new UiPath feed, source mapping, lock files, central versions | Repo | P1 | Now | M | [#83](https://github.com/marius-bughiu/super-activities/issues/83) |
| `ENG-06` | Supply chain: Dependabot, CodeQL, dependency review and NuGet audit | Repo | P1 | Now | S | [#6](https://github.com/marius-bughiu/super-activities/issues/6) |
| `ENG-09` | Repo: CONTRIBUTING, SECURITY, code of conduct, issue and PR templates | Repo | P1 | Now | S | [#5](https://github.com/marius-bughiu/super-activities/issues/5) |
| `ENG-10` | Spike: package naming, nuget.org prefix reservation and UiPath Marketplace readiness | Repo | P1 | Now | S | [#81](https://github.com/marius-bughiu/super-activities/issues/81) |
| `ENG-17` | Tests: in-process workflow host with XAML fixtures and golden-event assertions | Repo | P1 | Now | M | [#77](https://github.com/marius-bughiu/super-activities/issues/77) |
| `ENG-08` | Tools: fix IconRender culture-sensitive parsing and non-truncating writes | Repo | P3 | Now | S | [#1](https://github.com/marius-bughiu/super-activities/issues/1) |
| `ENG-05` | Packaging: API baselines, symbols, XML docs, metadata, per-package README and changelog | Repo | P1 | Next | M | [#82](https://github.com/marius-bughiu/super-activities/issues/82) |
| `ENG-07` | Release: generalize cross-package releases (dependency graph, ordering, publish guards) | Repo | P1 | Next | M | [#85](https://github.com/marius-bughiu/super-activities/issues/85) |
| `ENG-11` | Tests: uip rpa pack and analyze checks and a nightly real-executor run | Repo | P1 | Next | M | [#79](https://github.com/marius-bughiu/super-activities/issues/79) |
| `ENG-16` | Supply chain: SBOMs, build provenance attestations and a package-signing decision | Repo | P1 | Next | M | [#2](https://github.com/marius-bughiu/super-activities/issues/2) |
| `ENG-12` | Docs: samples and documentation site | Repo | P2 | Next | M | [#80](https://github.com/marius-bughiu/super-activities/issues/80) |
| `ENG-14` | Performance: benchmarks and an overhead budget for per-activity dispatch | Repo | P2 | Next | S | [#120](https://github.com/marius-bughiu/super-activities/issues/120) |
| `ENG-13` | Localization: resource-based display names and descriptions | Repo | P3 | Later | M | [#76](https://github.com/marius-bughiu/super-activities/issues/76) |
<!-- /GEN:EPIC:ENG -->

## Labels

Every roadmap item carries one `type/`, `area/`, `priority:`, `horizon:` and `size/` label, plus a `pkg/` label for
each package it touches (repository-wide work has none). Epics carry `type/epic` and roll up the highest priority and
earliest horizon of their items. Combine labels in the issue search to slice the roadmap, for example
`label:area/security-compliance label:"horizon:soon"` or `label:pkg/opentelemetry`.

`good first issue` marks small, well-specified starting points. `help wanted` marks items in self-contained activity packs
that contributors can pick up without deep knowledge of the Super runtime.

<!-- GEN:LABELS -->
| Label | Meaning |
| --- | --- |
| `type/epic` | Groups related roadmap items (sub-issues) |
| `type/feature` | New capability, activity or package |
| `type/enhancement` | Improvement to something that exists |
| `type/bug` | Defect in shipped code or docs |
| `type/tech-debt` | Internal cleanup with no user-facing feature |
| `type/docs` | Documentation, templates or content |
| `type/spike` | Time-boxed research or feasibility study before committing |
| `priority:p0` | Critical: correctness or security defect, or blocks most other work |
| `priority:p1` | High: core differentiator or strong demand |
| `priority:p2` | Medium: valuable, scheduled when capacity allows |
| `priority:p3` | Low: nice to have, or needs demand validation |
| `horizon:now` | Foundation work to do first |
| `horizon:soon` | First wave of new capability, once the foundation lands |
| `horizon:later` | Second wave; needs earlier items or more demand |
| `horizon:idea` | Needs a spike or demand signal before it is planned |
| `size/s` | Small: a few days |
| `size/m` | Medium: one to two weeks |
| `size/l` | Large: several weeks |
| `size/xl` | Extra large: multiple releases |
| `security` | Security-relevant change or vulnerability fix |
| `breaking-change` | Changes public behavior or API; needs a major version or migration path |
| `good first issue` | Good for newcomers |
| `help wanted` | Extra attention is needed |
| `area/foundation` | Super Extensions runtime and extension API |
| `area/observability` | Telemetry, tracing, metrics, logs and diagnostics |
| `area/security-ops` | SIEM integration, detection content and security-team activities |
| `area/security-compliance` | Audit evidence, governance, policy enforcement, data protection and supply chain |
| `area/ai-agents` | Coding agents, LLMs, MCP and agent guardrails |
| `area/building-blocks` | General-purpose activities: resilience, coordination, configuration, data utilities, testing |
| `area/enterprise-integration` | Messaging, APIs, ERP and industry formats |
| `area/developer-experience` | super CLI, templates, samples and docs for people and coding agents |
| `area/engineering` | Build, CI, release, packaging and this repo's supply chain |
| `pkg/*` | Package the issue changes or creates (see the package map) |
<!-- /GEN:LABELS -->

## How this roadmap was built

- **Code review** of the three packages, the build and the release pipeline. Findings cite files and lines in the issues.
- **Research** into UiPath's documentation, release notes, Marketplace and forum, plus Power Automate, Workato, n8n,
  Temporal and Blue Prism, in seven tracks:
  - the UiPath catalog
  - coding agents
  - security tooling
  - audit and governance
  - enterprise integration
  - observability
  - market and competitors
- **Adversarial verification** of every item: whether UiPath already ships it, dates, versions and licences, links,
  feasibility under the observe-only hook, and naming collisions.
- **A completeness review** of the whole roadmap: missing items, overlaps, priority inversions, dependency gaps and
  publication risks. A second revision and verification pass applied its findings.
- **A final review** of every issue's text and of this file (publication safety, internal consistency, hedged vendor
  claims, dependencies and labels) before the issues were published.

UiPath ships quickly: the CLI, skills and coding-agent features changed month to month in 2026. Each issue therefore
records what it assumes, and items are re-checked when they're picked up. Absence claims ("UiPath has no …") mean "not
found in documentation, Marketplace or forum as of December 2026". Corrections are welcome: comment on the issue.
