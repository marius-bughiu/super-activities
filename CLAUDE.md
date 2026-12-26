# CLAUDE.md

@AGENTS.md

This file documents the **versioning, CI, and release process**.

## Packages

This repo builds the NuGet packages in this table. Follow the [package identity decision](docs/package-identity.md).
Drop the leading `M.` for the project and assembly name, as in `M.Super.Activities` → `src/Super.Activities/`.

| PackageId | Project | Notes |
| --- | --- | --- |
| `M.Super.Activities` | `src/Super.Activities` | Retry With Backoff, Poll Until, Validate Arguments, Validate Data Table, Render Template and future [standalone activities](docs/activities-charter.md). |
| `M.Super.Json.Activities` | `src/Super.Json.Activities` | [JSON queries, edits, comparison, JSON Lines](docs/json-activities.md) and Validate JSON Schema without a dependency on another Super package. |
| `M.Super.Extensions.Abstractions` | `src/Super.Extensions.Abstractions` | [Observer and sink contracts](docs/extension-contracts.md) for .NET 6 without UiPath. |
| `M.Super.Extensions.Core` | `src/Super.Extensions.Core` | [Orchestrator API client](docs/orchestrator.md) and HTTP transport for .NET 6. Depends only on `M.Super.Extensions.Abstractions`. |
| `M.Super.Extensions` | `src/Super.Extensions` | Extensibility framework, `Super Initialize`, `Super Scope`, `Get Super Status` and [trace context](docs/trace-context.md). **Depends on `M.Super.Extensions.Abstractions` and `M.Super.Extensions.Core`.** |
| `M.Super.AppInsights.Activities` | `src/Super.AppInsights.Activities` | [App Insights transactions](docs/app-insights-transactions.md), Track Event and an [Azure workbook with alert rules](docs/app-insights-workbook.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Audit.Activities` | `src/Super.Audit.Activities` | Get Job Provenance, per-job provenance records, [Write AI Audit Record](docs/ai-audit-records.md) and the [audit trail](docs/audit-trail.md) with [evidence of controls](docs/audit-evidence.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Banking.Activities` | `src/Super.Banking.Activities` | [Bank statements and SEPA payment files](docs/bank-files.md) without a dependency on another Super package. |
| `M.Super.Calendar.Activities` | `src/Super.Calendar.Activities` | [Business days, deadlines and cron times](docs/business-calendar.md) without a dependency on another Super package. |
| `M.Super.CodingAgents.Activities` | `src/Super.CodingAgents.Activities` | [Runs of Claude Code and Codex](docs/coding-agents.md) as steps with a folder, an access level and limits. **Depends on `M.Super.Extensions`.** |
| `M.Super.Config.Activities` | `src/Super.Config.Activities` | [Typed configuration](docs/configuration-activities.md), validation and [feature flags](docs/feature-flags.md). **Depends on `M.Super.Extensions` and `M.Super.Json.Activities`.** |
| `M.Super.Coordination.Activities` | `src/Super.Coordination.Activities` | [Locks between robots](docs/coordination.md), [Run Once](docs/run-once.md) and [rate limits and circuit breakers](docs/resilience.md) without a dependency on another Super package. |
| `M.Super.Data.Activities` | `src/Super.Data.Activities` | [Parquet, Avro, YAML and CSV files](docs/data-files.md) without native libraries or a dependency on another Super package. |
| `M.Super.DataProtection.Activities` | `src/Super.DataProtection.Activities` | Offline [redaction, masking and tokens](docs/data-protection.md). **Depends on `M.Super.Extensions.Abstractions`** only. |
| `M.Super.Diagnostics.Activities` | `src/Super.Diagnostics.Activities` | [Flight recorder](docs/flight-recorder.md) for recent activity transitions, [run summaries](docs/run-summary.md) and [capture levels](docs/capture-level.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Edi.Activities` | `src/Super.Edi.Activities` | [X12 and EDIFACT files](docs/edi.md) with maps of the user, without dictionaries of the standards or a dependency on another Super package. |
| `M.Super.Governance.Activities` | `src/Super.Governance.Activities` | [Security and AI rules](docs/security-rules.md) for Workflow Analyzer and [AI usage with budgets](docs/ai-usage.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Guardrails.Activities` | `src/Super.Guardrails.Activities` | [Offline guardrails](docs/guardrails.md) for prompts and outputs. **Depends on `M.Super.Extensions`.** |
| `M.Super.Http.Activities` | `src/Super.Http.Activities` | [OAuth 2.0 token acquisition and caching](docs/oauth.md), [JWT, AWS and webhook signatures](docs/signing.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Mcp.Activities` | `src/Super.Mcp.Activities` | [Model Context Protocol client](docs/mcp.md) for stdio and Streamable HTTP servers. **Depends on `M.Super.Extensions`.** |
| `M.Super.Messaging.Activities` | `src/Super.Messaging.Activities` | [Messaging activities](docs/messaging.md) and the contract for brokers, without a dependency on another Super package. |
| `M.Super.Messaging.Kafka.Activities` | `src/Super.Messaging.Kafka.Activities` | Kafka connection with a [native client](docs/kafka-client.md). **Depends on `M.Super.Messaging.Activities`.** |
| `M.Super.Messaging.RabbitMQ.Activities` | `src/Super.Messaging.RabbitMQ.Activities` | RabbitMQ connection. **Depends on `M.Super.Messaging.Activities`.** |
| `M.Super.Messaging.ServiceBus.Activities` | `src/Super.Messaging.ServiceBus.Activities` | Azure Service Bus connection. **Depends on `M.Super.Messaging.Activities`.** |
| `M.Super.OpenTelemetry.Activities` | `src/Super.OpenTelemetry.Activities` | [OpenTelemetry traces](docs/opentelemetry.md) over OTLP/HTTP with [backend presets](docs/opentelemetry-backends.md) and [custom spans](docs/custom-spans.md), and [metrics](docs/metrics.md) of activities, jobs and transactions. [Log messages](docs/logs.md) are optional. **Depends on `M.Super.Extensions`.** |
| `M.Super.SecOps.Activities` | `src/Super.SecOps.Activities` | [Offline IOC toolkit](docs/ioc-toolkit.md) and [certificate checks](docs/certificates.md) without a dependency on another Super package. |
| `M.Super.Siem.Activities` | `src/Super.Siem.Activities` | [Security events](docs/security-events.md) for a SIEM, with [Splunk](docs/splunk.md), [Microsoft Sentinel](docs/sentinel.md) and [syslog](docs/syslog.md) destinations and a forwarder for [Orchestrator events](docs/orchestrator-events.md). **Depends on `M.Super.Extensions`.** |
| `M.Super.Testing.Activities` | `src/Super.Testing.Activities` | [Test helpers](docs/testing-activities.md) for tables, snapshots, faults and recordings. **Depends on `M.Super.Extensions` and `M.Super.Json.Activities`.** |
| `M.Super.Cli` | `src/Super.Cli` | Unreleased [.NET 10 tool](docs/cli.md) with `PackAsTool=true` and `ToolCommandName=super`. Bundles Core, Abstractions, the NuGet client libraries, Azure.Identity and the MCP SDK. The [guardrail kit](samples/agent-guardrails/README.md) shows it with hooks and pipelines. |

## Versioning (MinVer)

Published versions come from **Git tags**, computed by [MinVer]. A reviewed train also
records the intended tags in [release.json](.github/release.json).

- Each packable project sets its own `<MinVerTagPrefix>` (in its `.csproj`), so the packages version
  **independently**. The prefix is the package ID and `-v`, as in `M.Super.Activities-v`.
- Activities, Extensions and App Insights set a `2.0` floor for their breaking changes.
  Every other package starts at `1.0` with no validation baseline until its first stable release.
  Follow the [versioning and deprecation policy](docs/versioning.md) when updating
  the public API, package changelog and compatibility baseline.
- On a tagged commit the version is exactly the tag's version; commits after a tag auto-increment to the
  next patch as `-alpha.0.<height>`.
- MinVer is added once for all packable projects in `Directory.Build.targets`
  (`PackageReference Include="MinVer" PrivateAssets="all"`, gated on `IsPackable != false`).

## Tagging convention → release

Release a single package by pushing a tag `\<PackageId\>-v\<version\>`. For example, after
the first standalone activity is ready and tested, the release commands will be

```
git tag M.Super.Activities-v2.0.0
git push origin M.Super.Activities-v2.0.0
```

The same form works for each package in the [table](#packages). `M.Super.Extensions.Core-v1.0.0` releases
version 1.0.0 of `M.Super.Extensions.Core`.

Prerelease tags work too, e.g. `M.Super.Extensions-v2.0.0-rc.1`. Any other shape (a missing patch number, a leading
zero, build metadata, an unknown package) fails the release's first step, before anything is checked out.

The tag prefix selects the package. Except for [reserved train versions](#release-trains),
`release.yml` tests the whole solution, then packs and publishes only the tagged package.

### First standalone release

Keep [Write Message and its designer](tests/Super.TestFixtures) in tests. Run the
[Retry With Backoff](tools/robot-checks/retry/README.md),
[Poll Until](tools/robot-checks/poll/README.md) and
[validation](tools/robot-checks/validate/README.md) checks before releasing 2.0.0.
Run the [template](tools/robot-checks/template/README.md) check too.
Compare the IBAN lengths with the [current registry](docs/activities-charter.md#validate-arguments-and-validate-data-table).
The release tool reads the packed assembly without loading it. CI rejects the sample, a fixture
DLL and references to other Super packages. For every publication, the additional `--publish` check
requires a public, concrete workflow activity and major version 2 or above.

After confirming 2.0.0 on NuGet.org and testing an upgrade with the
[migration steps](docs/activities-charter.md#migrating-from-101), deprecate 1.0.1 as legacy.
Keep it listed and link to the migration guide. Verify the deprecation on the gallery and in
an isolated project with `dotnet list package --deprecated`.

## Workflows

- **`.github/workflows/ci.yml`** runs on pushes to `main`, on every pull request and as a reusable
  release check. The `suites` jobs run the activity tests against the locked UiPath runtime and the
  [Core tests](tests/Super.Extensions.Core.Tests) without a workflow host, in the four combinations
  of Windows/Linux and .NET 8/10. On .NET 10 they also run the suites of the tools. Two jobs share each combination.
  [parts.py](tools/coverage/parts.py) assigns the suites by their measured time and runs two at once. It finds a new suite
  by itself. Add its time to the table there. For another number of parts, change the `part` list in the workflow.
  The two `packages` jobs run the Python checks, then pack and check the packages. Both kinds of job cache NuGet packages by
  lock files and source configuration. The `suites` jobs upload their test results and coverage.
  The four `Activity tests` jobs always run. They fail unless every `suites` and `packages` job succeeded. Then they
  merge the coverage of their combination and enforce the floor. The ruleset of `main` requires these four names, so keep them.
  The `lint-workflows` job (Ubuntu) runs [actionlint] and fails if a `run:` block expands a `${{ }}`
  expression (pass values through `env:`, quoted) or if a `uses:` isn't pinned to a full commit SHA, in any
  workflow (`.yml` or `.yaml`) or composite action. The check first proves itself on a fixture with known problems.
  `.github/dependabot.yml` keeps those pins (and their version comments) current. All of this includes the workflow of the
  [guardrail kit](samples/agent-guardrails/README.md). A test keeps its actions, npm lock and rules equal to ours, so update both together.
  The job also compiles and lints the [Azure template](docs/sentinel.md#what-the-template-creates) with the Bicep CLI of the runner
  image. A warning fails it.
  A second step does the same for the [Application Insights template](docs/app-insights-workbook.md#what-is-checked) and compares the names in its queries
  with the telemetry conventions. No query runs.
  The job also runs the [detection rules](detections/README.md) against their samples and compiles their template. When you add an event
  or a field to the security record, check whether a rule should use it.
  The `windows-fips` job turns on the [Windows FIPS policy](docs/robot-compatibility.md#windows-fips-policy)
  after the build. Its two parts together run every suite. The `suites` jobs set `SUPER_TEST_EVENT_LOG=1`. On Windows,
  `EventLogTests` then registers the [event log](docs/event-log.md) with the packaged script, reads the
  events back and removes the log. Linux and other jobs skip these tests. The
  [cryptography check](tools/release-checks/test_crypto.py) runs in the `packages` jobs. It compares
  the [inventory](docs/security/cryptography.md) with `src/` and proves that weak algorithms stop the
  build of every shipped project.
  The [security pack check](tools/release-checks/test_security_pack.py) runs in the same step. It fails if a package
  in release.json has no page in the [security review pack](docs/security/README.md), or if a page lacks a
  section or a name from the code. It also restores a package with the example NuGet.config.
  The [coordination tests](docs/coordination-stores.md) also need real servers. The Windows parts with this suite use the SQL Server
  LocalDB of the runner image. The Linux parts use its PostgreSQL and start Redis 7.2 or Valkey and Azurite in containers. A missing
  server fails the job. Without one the same tests are skipped on your machine.
  The MCP suite starts [Super.Mcp.TestServer](tests/Super.Mcp.TestServer), a .NET 10 program with the MCP SDK, so
  the .NET 8 jobs need the .NET 10 runtime too.
  The suite of the coding agents starts [Super.CodingAgents.TestAgent](tests/Super.CodingAgents.TestAgent) in the same way.
  After packing, both `packages` jobs run `super deps agent-docs` on all packages. Any finding against the
  [content policy](docs/agent-docs-policy.md) fails the job.
  The `integration` job (Ubuntu) sends the trace of a sample job to an official OpenTelemetry Collector
  and compares it with the runtime's own records. Its version and SHA-256 are pinned in
  [service.sh](tools/integration/otel-collector/service.sh). Update both by hand. Releases reuse this
  workflow, so a failed download blocks them too. See [the runner](tools/integration/README.md).
  It then sends the metrics of several jobs to a real [Prometheus](tools/integration/README.md#prometheus), pinned in the same
  way, and compares the sums and the number of series.
  The `splunk` job does the same with a Splunk Enterprise container. It is skipped until the owner accepts Splunk's
  terms with the repository variable [`SUPER_SPLUNK_LICENSE`](tools/integration/README.md#splunk-enterprise).
  Report the skipped job as unverified.
  The [messaging tests](docs/messaging.md#tests-with-real-brokers) use replaced clients and the simulated cluster
  of the Kafka client in every job. The Windows parts with the Kafka suite have one more step that loads librdkafka from the package folder.
  The `brokers` job (Ubuntu) tests against Kafka and RabbitMQ in [containers](tools/integration/README.md#kafka-and-rabbitmq) and fails if a
  test is skipped.
  The `service-bus-emulator` job is skipped until the owner accepts Microsoft's terms with the repository variable
  [`SUPER_SERVICE_BUS_EMULATOR_LICENSE`](tools/integration/README.md#azure-service-bus-emulator) and the value `accepted`.
  No script accepts a license by itself. Report the skipped job as unverified.
- **`.github/workflows/benchmarks.yml`** runs the [workflow benchmarks](bench/README.md)
  every Tuesday, on demand and on changes to the harness. The Ubuntu `packages` job of CI
  also checks allocations on framework PRs. Run `python3 -B bench/run.py --dispatch-only`
  locally after editing the dispatcher. Timing alerts are advisory on shared runners.
- **`.github/workflows/uip-commands.yml`** compares the [command table of `super guard`](docs/agent-guard.md#change-the-command-table)
  with UiPath's published catalog every Monday, on demand and on changes to the table. The UiPath project
  checks also compare it with the help of the installed CLI. A command without a class fails the job.
- **`.github/workflows/release.yml`** runs on the package tags above.
  1. `resolve` checks the tag or manual choice before checkout. A push of a reserved tag stops here.
  2. `test` calls the CI workflow at the same commit. Every matrix leg must pass.
  3. `build` selects stable baselines before restore. It verifies versions, pins, docs, notices,
     Source Link and symbols for each package. The `nuget` artifact contains `plan.json`
     and one directory per package with its archives and release notes.
  4. `publish` requires a protected tag and approval in `nuget-publish`. It reads `NUGET_USER`,
     uses **trusted publishing** (`NuGet/login` and OIDC), checks NuGet listings and uploads
     each package with its symbols.
  5. `attest` runs once per published package without a source checkout. It writes GitHub
     provenance and CycloneDX attestations, then saves both Sigstore bundles.
  6. `verify` [checks the bundles](SECURITY.md#verify-a-release), the NuGet.org repository
     signature and every DLL from the Gallery. If verification fails, investigate before
     rerunning the failed job. Preserve the original artifacts and published versions.
  7. `github-release` creates one release per tag using its own changelog via `--notes-file`
     and attaches the archives, inventory and two bundles.

Both workflows give `GITHUB_TOKEN` read-only `contents` by default. Only `publish` and
`attest` get OIDC. Attestation and artifact metadata writes belong to `attest` alone.
Only `github-release` gets `contents: write`.

Manual runs default to a preview. Leave **Publish** unchecked. Choose one package to exercise
its independent release guards or `train` to preview coordinated changes. Inspect the
`.cdx.json` inventory and the two `.sha256` subject lists in the artifact. Previews never
create public attestations.

### Runtime compatibility and coverage

The activity tests run in-process. `WorkflowContractTests` checks the private members used by
`LiveExecutionHook` and `WorkflowReload` in the loaded System.Activities assembly.
`WorkflowProviderTests` and `WorkflowReloadTests` exercise [registration and persistence](docs/workflow-attachment.md).
`SegmentTests` and `AutomaticAttachTests` check the parts of a suspended job and attachment without Super Initialize.
`SeparateProcessTests` repeats both in new .NET processes.
`WorkflowProfileTests`, `WorkflowLifecycleTests` and `WorkflowFaultTests` check
[subscriptions and delivery](docs/workflow-events.md). `ActivityTimingTests` and
`StartTimeCapacityTests` compare activity callbacks with raw records and bound memory use.
These checks do not establish Robot
or Studio compatibility. Run one locally with
`dotnet test tests/Super.Extensions.Tests -f net8.0 --filter FullyQualifiedName~WorkflowContractTests`.

The [UiPath project checks](docs/robot-compatibility.md#reproduce-the-cli-checks)
run restore, analysis and packaging on Windows and Linux for every PR. Two Windows jobs share the projects. The
[injection check](tools/robot-checks/inject.py) installs the local `super` tool,
injects VB and C# projects twice and checks them with the UiPath CLI.
Run `dotnet test tests/Super.Cli.Tests -c Release` for the .NET 10 tool tests. Keep
`Super.RobotProbe` in the test feed only. The [nightly Robot check](docs/robot-compatibility.md#nightly-robot-check)
requires a licensed Windows image in a private test mirror. Report a skipped
executor job as unverified.

`canary.yml` repeats these suites, except `SeparateProcessTests`, and `ActivityFilterTests` on .NET 10 every Monday at 06:24 UTC, on manual dispatch
and on PRs changing the canary, attachment or reload implementation or those tests. One run resolves the newest UiPath packages, including prereleases.
The other substitutes System.Activities and System.Xaml built from CoreWF's `develop` branch.
A third job, `activity-metadata`, checks the UiPath type names in
[packages.json](tools/siem/packages.json) against the pinned archives. It also runs on PRs that change
`tools/siem` or `SecurityActivityMap.cs`. All three run read-only on separate runners. On scheduled failure, a separate job with only
`issues: write` opens one tracking issue if none is already open. Inspect the failed job's versions
and commit before updating any package or hook.

Each of the four `Activity tests` jobs reports line coverage in its job summary. The check excludes test fixtures
and merges hits from Core and the activity suites by assembly, source root plus file path and line.
Raise `tests/coverage-floor.txt` as all four
legs improve. A PR cannot lower the floor from its base commit. Use a fresh results directory
for each local measurement.

```bash
dotnet build -c Release
for tfm in net8.0 net10.0; do
  results="$(mktemp -d)"
  for suite in $(python3 -B tools/coverage/check.py --suites); do
    dotnet test "tests/$suite" -f "$tfm" -c Release --no-build \
      --settings tests/coverage.runsettings --collect:"XPlat Code Coverage" \
      --results-directory "$results/$suite" -- RunConfiguration.TreatNoTestsAsError=true
  done
  python3 tools/coverage/check.py "$results"
done
```

## Per-run configuration

Use [the shared resolver](docs/configuration.md) for all settings. Keep secrets out of
project defaults and diagnostics. Pass credentials with the Credentials input or a
job binding. New sink activities must honor the disable switches on standalone and
registered paths. Test named asset failure under both attach policies, isolated
settings on concurrent jobs, synthetic endpoints and the absence of values in logs.

Automatic sinks share the dispatcher's [volume policy](docs/volume-control.md).
Call `SinkPipeline.TryEnqueue` inside `OnActivityClosed` and `context.FlushOnCompletion`
at the root even when filtered. The [XAML fixtures](tests/Super.AppInsights.Activities.Tests/Workflows/README.md)
request immediate submission to check event order. Test defaults separately.

## Cross-package dependency (important)

The extension registration change is breaking. Publish **M.Super.Extensions.Abstractions**
first for the [observer and sink contracts](docs/extension-contracts.md), then
**M.Super.Extensions.Core** for the [portable client](docs/orchestrator-client.md).
Extensions depends directly on both. Use the same Abstractions version for both dependency paths.
Publish the new major **M.Super.Extensions** release with `SuperExtensionAttribute`,
`ForRun`, `IsRoot`, [run context](docs/run-context.md),
activity rules and `SuperExtensions.CaptureLogger` before the corresponding
**M.Super.AppInsights.Activities** release. Test upgrades with all four packages. Old App Insights
assemblies have no registration attribute. The package README describes host and plugin migration.
For each live Robot target in [#101](https://github.com/marius-bughiu/super-activities/issues/101),
install App Insights directly, check its entry in the published process's `project.json`
and run two Super Initialize activities without any App Insights activity. Check for one
[startup line](docs/diagnostics.md) with `status=Attached` and an `extension inventory`
naming the type, version and digest. Repeat with an allow-list excluding that type and
check that the inventory is empty.

Before tagging the App Insights migration, record the [exporter release checks](docs/app-insights-exporter.md#release-checks)
on the intended executors and test resource. The legacy query, [transaction](docs/robot-compatibility.md#verify-application-insights-transactions),
authentication and runtime checks are still pending on live systems. The query needs **Legacy events**, which the
3.0 release removes. The binding probe reproduces conflicts when an older
DiagnosticSource is already loaded. Keep the .NET 6 dependency support warnings visible.
Before announcing the workbook and the alert rules, deploy the packed `tools/azure-monitor/main.bicep` and run the
[checks with a real workspace](docs/robot-compatibility.md#verify-the-application-insights-workbook).

Release **M.Super.Audit.Activities** after the version of **M.Super.Extensions** that supports
provenance and AI records. Check Get Job Provenance and Write AI Audit Record with and without a registered sink.
Run one job with the [audit trail](docs/audit-trail.md) in a local folder, seal a value and attach a file, and check it with `super audit verify`. Every
released [format](docs/audit-trail.md#formats) must stay readable. Before announcing the Azure and AWS storage, run the
[live checks](docs/robot-compatibility.md#verify-the-audit-trail).

Release **M.Super.Banking.Activities** independently. It depends on no other Super package.
First compare its [country and currency lists](docs/bank-files.md#lists-that-change) with their sources and check a payment file
of both versions against the official schemas.

Release **M.Super.Calendar.Activities** at any time. It depends on no other Super package. Run the
[sample](samples/sla-deadline/README.md) with both holiday files and record the
[live checks](docs/robot-compatibility.md#verify-the-business-calendar-on-a-licensed-test-robot).

Release **M.Super.CodingAgents.Activities** after its **M.Super.Extensions** dependency.
First compare the options in [the design page](docs/coding-agents-design.md#documentation-that-was-read) with the current documentation of
both agents. Then run the [live checks](docs/robot-compatibility.md#check-the-coding-agent-activities) with one real run of each agent.

Release **M.Super.Config.Activities** after **M.Super.Extensions** and **M.Super.Json.Activities**.
Verify both dependency versions and test [configuration loading and validation](docs/configuration-activities.md)
with the restored YAML parser and JSON Schema evaluator. Check one [feature flag](docs/feature-flags.md) from a file and
one with a broken source.

Release **M.Super.Coordination.Activities** independently. It depends on no other Super package.
Check one [Lock Scope](docs/coordination.md) per provider and one [Run Once](docs/run-once.md),
[Rate Limit Scope and Circuit Breaker Scope](docs/resilience.md) per database and Redis on a real server.
Confirm that the archive has both schema scripts and no database driver, which each project adds itself.

Release **M.Super.Data.Activities** independently. It depends on no other Super package.
Check that the archive has no native library and that a file of the previous version keeps its
[column types](docs/data-files.md#types).

Release **M.Super.DataProtection.Activities** after its **M.Super.Extensions.Abstractions** dependency.
It does not need Extensions. Restore a [token](docs/token-format.md) of the previous version and compare
**Hash for Join** with telemetry in the `hmac` mode.

Release **M.Super.Diagnostics.Activities** after its **M.Super.Extensions** dependency.
Verify [flight recorder](docs/flight-recorder.md) output on failure and on an explicit flush.
Check that a successful workflow with no flush leaves no recording.
Check for one [run summary](docs/run-summary.md) record at the end of a run, also with `successPercent` 0.
Verify [capture levels](docs/capture-level.md) with a step inside and a step after Set Capture Level,
and with `SUPER_EXTENSIONS_CAPTURE_LEVEL` set for one run.

Release **M.Super.Edi.Activities** independently. It depends on no other Super package. Before the first release, have the
[segments and codes of the acknowledgments](docs/edi.md#no-dictionaries) reviewed against the terms of X12. Run the
[sample](samples/edi-orders/README.md) and check that no change added a dictionary, a code list or a copied example.

Release **M.Super.Governance.Activities** after its **M.Super.Extensions** dependency.
Check that the [rule check](docs/robot-compatibility.md#security-rules-in-studio) passed on both CLI platforms.
Run the [budget sample](samples/ai-budget/README.md) with and without a budget and confirm the
[AI usage](docs/ai-usage.md) on the job span.

Release **M.Super.Guardrails.Activities** after its **M.Super.Extensions** dependency.
Check the [offline evaluation](docs/guardrails.md) and verify that the archive has no JSON
Schema dependency. Workflows that need schema validation install **M.Super.Json.Activities** separately.

Release **M.Super.Http.Activities** after its **M.Super.Extensions** dependency.
Verify [token acquisition and cache clearing](docs/oauth.md) with a local test endpoint.
Check the ProtectedData dependency and confirm that the package restores without UiPath.WebAPI.Activities.
Before announcing the [signature activities](docs/signing.md), run their [live checks](docs/robot-compatibility.md#check-the-signature-activities).

Release **M.Super.Mcp.Activities** after its **M.Super.Extensions** dependency.
Check that the archive depends only on Extensions and the designer library. Call one tool of a
[local and a remote server](docs/robot-compatibility.md#check-the-mcp-activities) and confirm that a tool outside
the allow-list is never called.

Release **M.Super.Messaging.Activities** first, then **M.Super.Messaging.Kafka.Activities**,
**M.Super.Messaging.RabbitMQ.Activities** and **M.Super.Messaging.ServiceBus.Activities**, which depend on it.
None of them depends on **M.Super.Extensions**. Check that the `brokers` job passed for the commit. Before the Kafka
release, load librdkafka on the [intended Robots](docs/robot-compatibility.md#verify-messaging-on-a-licensed-test-robot).

Release **M.Super.OpenTelemetry.Activities** after its **M.Super.Extensions** dependency.
First [review the backend presets](docs/opentelemetry-backends.md#keep-the-presets-current).
Check that the archive depends only on Extensions and the designer library, send the
[sample](samples/opentelemetry/README.md) and the [custom spans](samples/custom-spans/README.md)
to a test collector and compare the traces. Send the [metrics sample](samples/metrics/README.md) twice and check that the
number of series stays the same. The names in the [conventions](docs/telemetry/1.2.0.md#metrics) are a contract for dashboards.

Release **M.Super.SecOps.Activities** independently. It depends on no other Super package.
First [refresh the Public Suffix List](tools/secops/README.md) and check that the archive has its
MPL-2.0 notice and no network library. Read the certificate of one public server with **Get Server Certificate**.

Release **M.Super.Siem.Activities** after its **M.Super.Extensions** dependency.
Check **Test Security Sink** and one classified [security event](docs/security-events.md), and confirm
that nothing is written while the forwarder is disabled. On a Windows machine, run the packed
`tools/Register-SuperEventLog.ps1`, check one [event](docs/event-log.md) and remove the log again.
Before announcing the Splunk destination, run the [checks with a real instance](docs/robot-compatibility.md#verify-the-splunk-destination).
Before announcing the Microsoft Sentinel destination, deploy the packed `tools/sentinel/main.bicep` into an empty resource group
and run the [checks with a real workspace](docs/robot-compatibility.md#verify-the-microsoft-sentinel-destination).
Before announcing the syslog destination, run the [checks with real receivers](docs/robot-compatibility.md#verify-the-syslog-destination).
Before announcing the Orchestrator forwarder, run its [live checks](docs/robot-compatibility.md#verify-the-orchestrator-forwarder).

Release **M.Super.Testing.Activities** after **M.Super.Extensions** and **M.Super.Json.Activities**.
Check that **Inject Fault** does nothing with the default settings, run the [test cases](samples/test-cases/README.md)
and record the [open checks](docs/robot-compatibility.md#check-the-testing-activities). The archive must
not depend on M.Super.Diagnostics.Activities or UiPath.Testing.Activities.

**Release each changed dependency first.** For a separate release, confirm its version is listed
on NuGet.org before tagging the consumer. A single consumer dry run exercises this same
source check. Preview Abstractions, Core, Extensions and App Insights together for this migration.

[release.json](.github/release.json) lists each package and its direct NuGet dependencies on siblings.
The CLI references Core at build time. Its tool archive includes Core and Abstractions under
`tools/net10.0/any/`, so the CLI has no NuGet dependency pins. The archive also holds Microsoft's
NuGet client libraries and `System.Security.Cryptography.Pkcs` for the [dependency audit](docs/dependency-audit.md)
and the timestamps of an [audit trail](docs/audit-trail.md#verify-a-trail),
and Azure.Identity and the MCP SDK for [`super trace` and `super mcp`](docs/trace-command.md).
[manifest.py](tools/release-checks/manifest.py) lists every library it may contain. Check that list and both Super
libraries when reviewing a CLI release. Each Super DLL has its own symbols, XML documentation and SBOM hash.
Run `python3 -B tools/release-checks/manifest.py --write` after changing this graph. GitHub reads
filters and options before checkout, so the generator keeps literal tag filters, manual choices
and the first-step allow-list in sync. CI checks the graph against project references and tag
prefixes, rejects cycles and exercises each generated choice.

For each direct dependency outside this run, [ReleaseTools](tools/ReleaseTools/DependencyPin.cs)
selects the highest eligible tag [reachable from HEAD](https://git-scm.com/docs/git-for-each-ref).
Stable releases and single-package previews select stable versions. A prerelease consumer can
also select prereleases. [NuGet version ordering](https://learn.microsoft.com/en-us/nuget/concepts/package-versioning)
puts `2.0.0` above `2.0.0-rc.10`, which in turn beats `2.0.0-rc.2`. Changes under the dependency's
`src/<Assembly>` directory since that tag stop the pack. For Extensions and the CLI,
the check and train preview also include `src/Shared/*.cs`. Extensions also compiles
`src/Shared/Analyzer/*.cs`. Governance compiles both and `src/Shared/Secrets/*.cs`. The CLI also
includes `src/Shared/Secrets/*.cs`. Extensions and the CLI compile `src/Shared/Policy/*.cs`, which holds the
[signed policy](docs/signed-policy.md). Abstractions includes `src/Shared/Secrets/SecretFormats.cs`. Extensions and DataProtection also compile
`src/Shared/Redaction/*.cs`, and the CLI only `RedactedText.cs` in it. Guardrails and the CLI include `src/Shared/Guardrails/*.cs`.
Activities, Coordination, JSON and Testing include `src/Shared/Business/*.cs`.
HTTP, MCP, Audit and SIEM compile `src/Shared/OAuth/*.cs`. HTTP, Audit and SIEM also compile `src/Shared/OAuthClient/*.cs`.
Audit and SIEM compile `src/Shared/Azure/*.cs`.
Audit and the CLI compile `src/Shared/Chain/*.cs`. Audit compiles `src/Shared/Cloud/*.cs`, and HTTP only `AwsSignature.cs` in it. Coordination, MCP and Messaging compile `src/Shared/Scopes/*.cs`, and MCP
compiles `src/Shared/Processes/*.cs`. CodingAgents compiles both.
Governance also compiles `src/Shared/Processes/PackageLauncher.cs` and `src/Shared/Policy/McpServerList.cs`.
Banking, JSON, Data and EDI include `src/Shared/Files/*.cs`. Config and Data include `src/Shared/Yaml/*.cs`.
Coordination and the Kafka package compile `src/Shared/Native/*.cs`, which finds native files in the package folder.
The CLI includes both bundled project directories.
The error identifies public API file changes
separately. This conservative check includes documentation. Check shared build inputs such as
`Directory.Packages.props` in review because they sit outside those directories.

`SuperReleasePins` points MSBuild to a temporary directory with one version per dependency.
For indirect dependencies, the build and SBOM read the minimum version from the exact
parent archive. Outside a train, the build downloads the parent from NuGet.org, verifies
its signature and compares each child’s tagged source with this checkout.
The tagged project's own version still comes from MinVer. Every framework group in the resulting
`.nuspec` must declare exactly the planned sibling IDs and minimum versions. Consumers can resolve
a higher compatible version. To exercise a single stable selection, run

```sh
dotnet test tests/ReleaseTools.Tests -c Release
dotnet run --project tools/ReleaseTools -c Release -- pin M.Super.Extensions-v 2.0.0 --check-source
```

## Release trains

One [release queue](https://docs.github.com/en/actions/how-tos/write-workflows/choose-when-workflows-run/control-workflow-concurrency)
serializes all packages and manual runs. Up to 100 runs can wait. Arrival order can differ from
push order. For dependent releases use one train, which publishes sequentially in graph order.
Each tag is prepared by an administrator. The train runs the publisher directly, so it works
even when [more than three tags are pushed together](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#push).

1. Preview with `gh workflow run release.yml --ref main -f package=train`. With an empty
   `train` object this builds projects changed since their previous stable tags, including
   new projects. This discovery mode cannot publish.
2. In a release PR, set `train` in [release.json](.github/release.json) to the reviewed
   versions of the changed packages to ship. Include changes from shared files as needed.
   For example, use `{"M.Super.Extensions.Abstractions":"1.0.0","M.Super.Extensions.Core":"1.0.0","M.Super.Extensions":"2.0.0","M.Super.AppInsights.Activities":"2.0.0"}`
   for the matched migration **after** the [exporter checks](docs/app-insights-exporter.md#release-checks).
   Plan the standalone package and CLI independently. Preview again on the intended commit. A planned preview
   uses the requested versions before their tags exist, including planned Core and Abstractions
   versions in the CLI bundle. Inspect the artifact and each pin.
3. In the same PR, review the [security pack](docs/security/README.md#keep-this-pack-current). Do this for a
   single package too. For each package to ship, compare `git diff <last tag> -- src/<Project> src/Shared` with its page.
   Most packages compile a part of `src/Shared`. The project file names it. Look for new destinations, data, local files,
   secrets, permissions, cryptography and failure behavior.
   Then set **Last review** in the overview and check the [dated facts](docs/security/README.md#facts-that-expire).
   If the pack changed, say so in the changelog of the package. The changelog becomes the release notes.
4. For an approved release, tag the exact reviewed commit with all planned versions.
   Push the tags together and dispatch once on a member tag. For the example above, from a clean
   checkout of the reviewed commit, the following commands **start a real release**.

```sh
git tag M.Super.Extensions.Abstractions-v1.0.0
git tag M.Super.Extensions.Core-v1.0.0
git tag M.Super.Extensions-v2.0.0
git tag M.Super.AppInsights.Activities-v2.0.0
git push --atomic origin refs/tags/M.Super.Extensions.Abstractions-v1.0.0 \
  refs/tags/M.Super.Extensions.Core-v1.0.0 \
  refs/tags/M.Super.Extensions-v2.0.0 refs/tags/M.Super.AppInsights.Activities-v2.0.0
gh workflow run release.yml --ref M.Super.Extensions-v2.0.0 -f package=train -f publish=true
```

5. All member tags must point at this commit. Check the CI results, `plan.json`, archives and
   notes before approving the deployment. The publisher checks for duplicate versions and uses
   [NuGet registration metadata](https://learn.microsoft.com/en-us/nuget/api/registration-base-url-resource)
   to verify every external pin before the first upload. It allows 30 seconds for external
   indexing, and up to 10 minutes per new in-train dependency before uploading a consumer.
   The 40-minute total budget leaves time within the trusted publishing grant.
6. Verify the [published packages and symbols](docs/versioning.md#symbols-and-publication),
   then clear `train` back to `{}` when updating the stable baselines.

**Recovery.** An existing version, even an unlisted one, stops publication. Inspect NuGet,
the uploaded symbols and the artifact before retrying. If no upload occurred, rerun the
failed job after resolving the cause. For a partial upload, preserve every published tag,
complete missing GitHub releases from the verified artifact and plan only the remaining
packages with fresh versions. An unpublished stable tag can block later baseline restores.
Before abandoning one, an administrator must confirm the version was never accepted or queued
by NuGet and retire only that unused tag. Never move a published tag.

## Local packing

`pack.ps1` builds all packages to `./artifacts` with a **single shared** version
(`2.0.0-local.<seconds-since-2020>`) via `-p:MinVerVersionOverride`. This keeps dependency versions
in sync for a local feed, including Core and Abstractions. Releases derive each version from its own tags.

```powershell
.\pack.ps1
dotnet nuget add source <repo>\artifacts -n super-local   # one-time, to consume locally
```

## One-time setup (already required for publishing)

1. **GitHub** → repo Settings → Environments → create an environment named **`nuget-publish`**.
2. **NuGet.org** → account → Trusted Publishing → configure **one policy** for the NuGet
   owner `marius.bughiu`. Set GitHub owner `marius-bughiu`, repository `super-activities`,
   workflow `release.yml` and environment `nuget-publish`. The [NuGet policy applies to all
   packages owned by that account](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
   The `M.Super.*-v*` glob belongs to the GitHub release controls. The workflow validates
   each package ID against its explicit list before building or publishing.
3. **GitHub** → repo Settings → Secrets and variables → Actions → add a repository secret **`NUGET_USER`**
   holding that nuget.org profile name. Without it, `publish` stops with a message saying so.

### Release controls

- The `nuget-publish` [deployment environment](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)
  accepts only **tags** matching `M.Super.*-v*`. The repository owner is the required reviewer.
  Leave **Prevent self-review** off so the sole maintainer can approve a release they tagged.
- The tag ruleset **Restrict Super release tags to repository admins** limits creation,
  updates and deletion of `M.Super.*-v*` to repository administrators. Keep published tags fixed.
- Under **Settings → Actions → General**, require full-length commit SHAs for actions.
  The `main` branch also requires all four activity test jobs from GitHub Actions.
  An administrator can add both **Windows FIPS policy** jobs once they pass there. Releases already
  wait for them, because they call the same workflow.

Run `bash tools/release-checks/check-settings.sh` from the checkout with an administrator's GitHub CLI
login and `jq` to check the live release controls. This reads settings and the secret name only.
Keep that login out of PR jobs. CI instead runs `bash tools/release-checks/test-tags.sh` with
Mike Farah's `yq` v4 to test the workflow's actual first step without pushing tags.

On the next intended release, check that the tag resolves to the expected commit, the test
matrix passes and `publish` waits for review. Inspect the package artifact before approving
the deployment, then check both NuGet.org and the GitHub release. After a stable release,
update the [supported version](SECURITY.md#supported-versions) of that package. A manual dry run cannot
exercise the approval prompt or the NuGet trusted publishing exchange.

### Coordinate security releases

Keep unresolved reports in [private reporting](SECURITY.md). Follow the timing agreed with
the reporter. For the upgrade from 1.0.1, [#110](https://github.com/marius-bughiu/super-activities/issues/110)
requires the fixed packages to ship before publication of advisories or deprecation.

1. In the private record for **each** fix, check the exact package IDs, tagged source,
   published artifacts and configuration needed for exposure. Record the CVSS version,
   vector, score, rationale and advisory decision, including reasons for any decision against
   publication. The 1.0.1 tags for Extensions and App Insights resolve to `9346d2f`.
   Track Event was absent from that release. Do not assign a range to unverified versions.
2. Before packing, prepare any warranted [draft advisory](https://docs.github.com/en/code-security/tutorials/fix-reported-vulnerabilities/write-security-advisories)
   privately. Use one entry per NuGet ID and affected range, with its first patched version,
   mitigations and the [remediation guide](docs/telemetry-remediation.md). Request a CVE through
   GitHub if appropriate and none exists. Coordinate when to include assigned advisory URLs
   in the package README and notes. Keep draft details private. A [published NuGet README](https://learn.microsoft.com/en-us/nuget/nuget-org/package-readme-on-nuget-org)
   needs a new package version to change. Check the permanent public links in each packed artifact.
3. Use the protected release workflow. Confirm both fixed packages are available from NuGet.org,
   inspect the resolved versions in a clean project and record the upgrade test. Then finalize
   each severity decision and [publish warranted advisories](https://docs.github.com/en/code-security/how-tos/report-and-fix-vulnerabilities/fix-reported-vulnerabilities/publish-repository-advisory).
   Link each public advisory from the GitHub release, [changelog](CHANGELOG.md), security policy
   and package documentation. Verify the public URLs and any CVE status.
4. On nuget.org, [deprecate](https://learn.microsoft.com/en-us/nuget/nuget-org/deprecate-packages)
   only the verified affected releases. Select the matching reason and the exact fixed version
   of the same ID as the alternate. Keep the packages listed. Verify the gallery, alternate ID
   and version and `dotnet list package --deprecated` in an isolated sample. Record the results.
   Studio consumers may need to check project dependencies manually.

## Restoring and updating dependencies

Use the .NET 10 SDK (`global.json` selects the latest installed stable 10.0 feature band)
and C# 14. Building the activity assemblies still targets `net6.0`. Install the .NET 8 runtime
alongside the .NET 10 SDK to run both test targets locally.

Run `dotnet restore --locked-mode --configfile nuget.config` from the repository root.
`nuget.config` puts packages in `.nuget/packages` to avoid reusing a user-wide cache that
[bypasses source mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping).
Unset `NUGET_PACKAGES` if you have overridden the cache location. UiPath packages, the designer
library, its test host metadata and five specific Roslyn IDs come from the [Official feed](https://docs.uipath.com/studio/standalone/2026.10/release-notes/2026-10-0).
The feed supplies the Studio-compatible Workflow build and its Roslyn dependencies at
`4.5.0-2.22527.10`. Remaining packages come from NuGet.org.

Change direct versions only in `Directory.Packages.props`. Run `dotnet restore --force-evaluate`,
review and commit the affected `packages.lock.json` files, then repeat the locked restore.
[Central transitive pinning](https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management)
is off to keep transitive dependencies out of the generated package's direct dependency list.
CI rejects approximate restores (NU1603) and checks that a stable pack succeeds. To reproduce
the pack check locally, run `dotnet pack --no-restore -c Release -o artifacts -p:MinVerVersionOverride=1.0.0`.
A prerelease dependency on a stable package is an error (NU5104).

### Dependency review

[Dependabot](.github/dependabot.yml) groups weekly NuGet version updates separately from
security updates. The [benchmark tool and compiler](bench/README.md) have a separate version
group so a compiler mismatch will not delay other updates. Keep the dependency graph, automatic dependency submission, alerts and
security updates enabled in repository settings. Handle alerts for the ignored UiPath
Workflow, Activities API, ViewModels, CodedWorkflows and test metadata packages manually. These must match
Studio. Follow the [compatibility checks](docs/robot-compatibility.md) when changing them.
The tests of [coded workflows](docs/coded-workflows.md) reference CodedWorkflows 24.10.0 on .NET 8 and
26.10.0 on .NET 10. Raise these versions by hand for a new Studio release.
Keep the anonymous Official feed in both `nuget.config` and the NuGet job's `registries`.
[Dependabot's proxy](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/manage-your-dependency-security/resolve-a-blocked-host)
requires the explicit registry to restore the solution, including ignored dependencies.
Check every bot PR for changes to central versions and all affected locks. If necessary,
run `dotnet restore --force-evaluate --configfile nuget.config`, inspect the diff and
commit the refreshed locks before merging.

The JSON package needs the same [Newtonsoft.Json](docs/json-activities.md#jsonnet-version) as UiPath's newest
packages. Before raising it, repeat the restore table there and run the JSON suite with the older DLLs.

The JSON package pins `Corvus.Text.Json` exactly. When changing the evaluator, review the
[schema engine decision](docs/json-schema-engine.md), update the [archive check](tools/release-checks/notices.py)
and verify the [UiPath CLI probe](docs/robot-compatibility.md) against the new lock file.

[Dependency review](.github/workflows/dependencies.yml) checks new dependencies in the
GitHub graph. [Automatic submission](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/secure-your-dependencies/submit-dependencies-automatically)
runs on the default branch. The graph can lag a PR, so CI also checks every locked
NuGet package on the proposed revision. Reproduce locally with .NET 10, Python 3 and yq v4.

```bash
bash tools/dependencies/audit.sh
policy=.github/workflows/dependencies.yml
python3 -B tools/dependencies/licenses.py --allow-licenses "$(yq '.env.ALLOW_LICENSES' "$policy")" \
  --allow-dependencies-licenses "$(yq '.env.LICENSE_EXCEPTION' "$policy")"
dotnet list package --deprecated --include-transitive --no-restore
python3 -B -m unittest discover tools/dependencies
bash tools/dependencies/test-dependabot.sh  # also requires jq
```

The [NuGet audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) uses
NuGet.org's advisory data for all sources. High and critical advisories (NU1903/NU1904)
and unavailable audit data (NU1900/NU1905) fail CI. Review lower severities and deprecations
in the job log. A package from another feed may lack public advisory data.

Both checks share the SPDX list and the package exceptions in the workflow. These packages have one:

- `System.Activities.ViewModels` for its UiPath MSSA terms.
- `librdkafka.redist` for the [libraries in its files](docs/kafka-client.md#licenses).
- `Apache.Arrow` because its license file is the one of the whole Arrow project. It also lists the terms of code
  that is not in this package. Only the tests of `M.Super.Data.Activities` use it, through ParquetSharp.
- `@uipath/cli` for its UiPath terms. The UiPath checks and the
  [guardrail kit](samples/agent-guardrails/README.md) install it from npm. We do not distribute it.

An entry with a version needs a new review for each update.

For each new or changed `Manual review` entry, inspect the package,
linked terms and feed agreement, then record the license and redistribution decision in the PR.
Resolve unclear terms before merging. A missing license does not grant permission.

The weekly [Scorecard](.github/workflows/scorecard.yml) sends repository practice results
to GitHub code scanning only. [CodeQL](.github/workflows/codeql.yml) runs the two local
maintainability queries on PRs, pushes to main and weekly. They flag parameterless async
void methods and missing or duplicate workflow names. Default security queries are disabled.

### Designer compatibility

For a ViewModels update, build a local feed with `pack.ps1`. In each of Studio 2024.10, 2025.10
and 2026.10, enable the local and Official feeds, install that AppInsights build in a Windows
project, and drag **Super Initialize**, **Super Scope**, **Get Super Status** and **Track Event** into Main.
Drop two Write Line steps and a nested scope into the outer scope. Save, reopen and
check each direct child's order against the [scope fixture](docs/robot-compatibility.md).
Check the initialization note, event name, all four SVG icons, property tooltips and
**Event Properties** dictionary editor. Bind **Status** to a `Super.Extensions.SuperStatus`
variable. Set an event name and add an integer row with key `ItemCount`. Save, reopen,
validate and check the status binding and exported dimension.
Record the Studio build and result for each run. Desktop rendering with `1.20251103.2` remains
unverified on all three versions. The automated tests run without the Studio designer.

## Build / test cheatsheet

```powershell
dotnet build -c Release      # build all
dotnet test  -c Release      # run all tests
.\pack.ps1                   # local nupkgs to .\artifacts
```

[MinVer]: https://github.com/adamralph/minver
[actionlint]: https://github.com/rhysd/actionlint
