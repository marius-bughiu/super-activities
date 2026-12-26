# Contributing to Super Activities

Start with the [open issues](https://github.com/marius-bughiu/super-activities/issues) or
[roadmap](ROADMAP.md). Look for `good first issue` for a small change or `help wanted` for a
self-contained activity. Check for an existing discussion before proposing a new feature.
Use the [issue forms](https://github.com/marius-bughiu/super-activities/issues/new/choose) for
bugs, features and activity requests.

Follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report suspected vulnerabilities
[privately](SECURITY.md). Remove credentials, connection strings and personal data from
logs, screenshots and sample workflows before sharing them.

## Build and test

Clone the repository with Git. Install the [.NET 10 SDK](global.json) and the .NET 8 runtime.
Leave `NUGET_PACKAGES` unset so [NuGet](nuget.config) uses the repository's package cache.
Run these commands from the repository root in PowerShell or Bash.

```sh
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet build -c Release --no-restore
dotnet test -c Release --no-build -m:2 -p:TestTfmsInParallel=false
```

The test command runs up to two projects at once and tests their target
frameworks in sequence to reduce contention in timing and shutdown tests.

The activity libraries, Core and Abstractions target [`net6.0`](docs/target-frameworks.md). CI tests them on .NET 8
and 10 on both Windows and Linux. The [Super CLI](docs/cli.md) and its tests target
`net10.0`. After building, try
`dotnet run --project src/Super.Cli -c Release --no-build -- --help`.
The tests run without Studio or a Robot. The [integration tests](tools/integration/README.md) need a
real server, such as the OpenTelemetry Collector or Splunk. CI runs them on Linux and this command skips them.
When changing a dependency, edit [central versions](Directory.Packages.props)
and follow the [lock file procedure](CLAUDE.md#restoring-and-updating-dependencies).

For tracking or discovery changes, run the [XAML fixtures and compare expected events](tests/Super.AppInsights.Activities.Tests/Workflows/README.md).
The [analyzer tests](tests/Super.Extensions.Tests/SuperInitializeAnalyzerTests.cs) exercise
the registered SUPER-001 and SUPER-007 callbacks with workflow and project models.
The [Super CLI tests](tests/Super.Cli.Tests) use the same [placement fixtures](tests/Super.Extensions.Tests/AnalyzerFixtures).
Keep these aligned with the [UiPath CLI and Studio checks](docs/robot-compatibility.md#workflow-analyzer). The
[metadata tests](tests/Super.AppInsights.Activities.Tests/MetadataTests.cs) resolve activity
and designer types, check embedded icons and match explicit designer bindings to CLR properties.

For changes to these instructions or the issue forms, run `python3 tools/community/test_guidance.py`
with [Mike Farah's yq v4](https://github.com/mikefarah/yq) on your path. The
[contributor checks](.github/workflows/community.yml) also run the build commands above on
fresh Windows and Linux checkouts. Two jobs per system share the suites.

## Find the right project

| Directory | What to change here |
| --- | --- |
| [Super.Activities](src/Super.Activities) | Standalone building blocks that meet the [package charter](docs/activities-charter.md), including [retries, polling, input validation and templates](tests/Super.Activities.Tests) |
| [Super.Audit.Activities](src/Super.Audit.Activities) | [Job provenance](docs/job-provenance.md), [AI audit records](docs/ai-audit-records.md), the signed [audit trail](docs/audit-trail.md) with [evidence](docs/audit-evidence.md), package identity and [assembly inventory tests](tests/Super.Audit.Activities.Tests) |
| [Super.Banking.Activities](src/Super.Banking.Activities) | [Bank statements and SEPA payment files](docs/bank-files.md) with own readers for camt, MT940 and BAI2, checks before a payment file is written and [tests with invented files](tests/Super.Banking.Activities.Tests) |
| [Super.Calendar.Activities](src/Super.Calendar.Activities) | Standalone [business calendar](docs/business-calendar.md) with holiday sources, deadlines, cron times and [workflow tests](tests/Super.Calendar.Activities.Tests) |
| [Super.Config.Activities](src/Super.Config.Activities) | [Layered configuration](docs/configuration-activities.md), typed settings, validation, [feature flags](docs/feature-flags.md) and [workflow tests](tests/Super.Config.Activities.Tests) |
| [Super.Coordination.Activities](src/Super.Coordination.Activities) | [Locks between robots](docs/coordination.md), [Run Once](docs/run-once.md), [rate limits and circuit breakers](docs/resilience.md), the [stores](docs/coordination-stores.md) behind them and their [tests](tests/Super.Coordination.Activities.Tests), some of which need a server |
| [Super.Diagnostics.Activities](src/Super.Diagnostics.Activities) | [Flight recorder](docs/flight-recorder.md), failure handling, [run summary](docs/run-summary.md), [Set Capture Level](docs/capture-level.md) and [workflow tests](tests/Super.Diagnostics.Activities.Tests) |
| [Super.Governance.Activities](src/Super.Governance.Activities) | [Security and package rules](docs/security-rules.md) for Workflow Analyzer and [AI usage with budgets](docs/ai-usage.md), with [rule and workflow tests](tests/Super.Governance.Activities.Tests) |
| [Super.Data.Activities](src/Super.Data.Activities) | [Parquet, Avro, YAML and CSV files](docs/data-files.md) with own format code, [limits for untrusted files](docs/data-files.md#files-from-others) and [tests against other implementations](tests/Super.Data.Activities.Tests). It shares [YAML code](src/Shared/Yaml) with Config |
| [Super.DataProtection.Activities](src/Super.DataProtection.Activities) | [Redaction, masking and tokens](docs/data-protection.md), the [token format](docs/token-format.md) and [workflow tests](tests/Super.DataProtection.Activities.Tests). It shares [redaction code](src/Shared/Redaction) with Extensions |
| [Super.Edi.Activities](src/Super.Edi.Activities) | [X12 and EDIFACT](docs/edi.md) reader, writer, maps and acknowledgments, with [round trips of random interchanges](tests/Super.Edi.Activities.Tests/RoundTripTests.cs). Never add a dictionary, a code list or an example from the standards |
| [Super.Guardrails.Activities](src/Super.Guardrails.Activities) | [Offline guardrails](docs/guardrails.md) for untrusted text, prompts, model output and markup, with [workflow tests](tests/Super.Guardrails.Activities.Tests) |
| [Super.Http.Activities](src/Super.Http.Activities) | [OAuth 2.0](docs/oauth.md) token acquisition, caching, [signatures](docs/signing.md) and [workflow tests](tests/Super.Http.Activities.Tests) |
| [Super.Json.Activities](src/Super.Json.Activities) | Standalone JSON queries, edits, comparison, JSON Lines and schema validation with their [workflow tests](tests/Super.Json.Activities.Tests) |
| [Super.CodingAgents.Activities](src/Super.CodingAgents.Activities) | [Runs of coding agents](docs/coding-agents.md), their [design](docs/coding-agents-design.md) and [workflow tests](tests/Super.CodingAgents.Activities.Tests) with a [program](tests/Super.CodingAgents.TestAgent) that stands in for an agent. It shares [process code](src/Shared/Processes) with the MCP package. |
| [Super.Mcp.Activities](src/Super.Mcp.Activities) | [Model Context Protocol client](docs/mcp.md), its [design](docs/mcp-client.md) and [workflow tests](tests/Super.Mcp.Activities.Tests) against a [server](tests/Super.Mcp.TestServer) built with the official SDK. It shares [OAuth code](src/Shared/OAuth) with HTTP, [scope code](src/Shared/Scopes) with Coordination and Messaging and contains [process control](src/Shared/Processes) for local servers |
| [Super.Messaging.Activities](src/Super.Messaging.Activities) | Shared [messaging activities](docs/messaging.md), the [contract for brokers](docs/messaging.md#add-another-broker) and [workflow tests](tests/Super.Messaging.Activities.Tests) with a fake broker |
| [Super.Messaging.Kafka.Activities](src/Super.Messaging.Kafka.Activities) | Kafka connection, offset commits, the [native client](docs/kafka-client.md) and [tests](tests/Super.Messaging.Kafka.Activities.Tests) with a simulated cluster |
| [Super.Messaging.RabbitMQ.Activities](src/Super.Messaging.RabbitMQ.Activities) | RabbitMQ connection, publisher confirms, dead-letter copies and [tests](tests/Super.Messaging.RabbitMQ.Activities.Tests) |
| [Super.Messaging.ServiceBus.Activities](src/Super.Messaging.ServiceBus.Activities) | Azure Service Bus connection, lock renewal and [tests](tests/Super.Messaging.ServiceBus.Activities.Tests) |
| [Super.OpenTelemetry.Activities](src/Super.OpenTelemetry.Activities) | [OpenTelemetry traces](docs/opentelemetry.md), the [custom span activities](docs/custom-spans.md), the [metrics](docs/metrics.md), the [log messages](docs/logs.md), the [OTLP encoder](docs/opentelemetry-exporter.md), the [backend presets](docs/opentelemetry-backends.md#keep-the-presets-current) and the [receiver and collector tests](tests/Super.OpenTelemetry.Activities.Tests) |
| [Super.SecOps.Activities](src/Super.SecOps.Activities) | [Indicators of compromise](docs/ioc-toolkit.md) and STIX 2.1 without a network, [certificates](docs/certificates.md) of servers and Windows stores, the [Public Suffix List](tools/secops/README.md) and the [labelled corpus](tests/Super.SecOps.Activities.Tests/Corpus) |
| [Super.Siem.Activities](src/Super.Siem.Activities) | [Security events](docs/security-events.md), their [record format](docs/telemetry/security/1.2.0.md), the [Windows event log](docs/event-log.md), the [Splunk](docs/splunk.md), [Microsoft Sentinel](docs/sentinel.md) and [syslog](docs/syslog.md) destinations, the [Orchestrator forwarder](docs/orchestrator-events.md) and [workflow tests](tests/Super.Siem.Activities.Tests). The [activity map](src/Super.Extensions/SecurityActivityMap.cs) is in Extensions and [pinned to UiPath packages](tools/siem/README.md). |
| [Super.Testing.Activities](src/Super.Testing.Activities) | [Test helpers](docs/testing-activities.md): table comparison, snapshots, fault injection and checks of a recording. The [test cases](samples/test-cases) run in the [tests](tests/Super.Testing.Activities.Tests) with a [stand-in](tests/Super.UiPathTestingStandIn) for Verify Expression |
| [Super.TestFixtures](tests/Super.TestFixtures) | Shared non-packable activities and designers for workflow tests |
| [Super.Extensions.Abstractions](src/Super.Extensions.Abstractions) | Versioned observer and sink contracts without UiPath or designer dependencies |
| [Super.Extensions.Core](src/Super.Extensions.Core) | [Orchestrator API client](docs/orchestrator.md) and outbound HTTP transport shared by the CLI and Extensions. Keep [workflow dependencies in Extensions](docs/orchestrator-client.md). |
| [Super.Extensions](src/Super.Extensions) | Super Initialize, [Super Scope](docs/super-scope.md), Get Super Status, [trace context](docs/trace-context.md), [coded runs](docs/coded-workflows.md), discovery, tracking, redaction and Workflow Analyzer rules |
| [Super.AppInsights.Activities](src/Super.AppInsights.Activities) | [Application Insights transactions](docs/app-insights-transactions.md), delivery, project settings, Track Event and the [Azure template](docs/app-insights-workbook.md) with its [check](tools/appinsights/templates.py) |
| [Super.Cli](src/Super.Cli) | The unreleased `super` .NET tool for project checks, injection, Orchestrator job listings, [package inventories](docs/project-sbom.md), [dependency audits](docs/dependency-audit.md), [checks of text for coding agents](docs/agent-docs.md), [workflow comparisons](docs/diff.md), the [access report](docs/access-report.md), [job traces](docs/trace-command.md), [reviews of agent changes](docs/provenance.md), [estate inventories](docs/scan.md) and the [hook for coding agents](docs/agent-guard.md) with its [command table](docs/agent-guard.md#change-the-command-table) |
| [Shared](src/Shared) | Project entry points and initialization placement rules compiled into both Extensions and the CLI. Each subfolder serves [only some packages](tools/release-checks/release.py). Activities and JSON share the [business exception](src/Shared/Business), and Activities and Coordination share the handling of exception names. Redaction and analysis share the [credential formats](docs/redaction-policy.md). |
| [skills](skills) | [Skills for coding agents](docs/agent-skills.md) that users copy into their projects. The [tests](tests/Super.Cli.Tests/AgentDocs/SkillsTests.cs) compare them with the commands and settings. |
| [tests](tests) | xUnit tests for activities, designers, extensions and tools |
| [detections](detections/README.md) | Detection rules for the security events in Sigma, KQL and SPL with samples. Their [tests](tools/siem/README.md#check-the-detection-rules) are in `tools/siem`. |
| [tools](tools) | Package checks, release tooling, coverage, [integration tests](tools/integration/README.md) and UiPath compatibility probes |

### Add an activity

1. Follow the [Write Message test fixture](tests/Super.TestFixtures/WriteMessage.cs) for a simple activity. Choose a
   distinct type and display name. Avoid UiPath activity names and the `uip` namespace. Give
   Workflow Analyzer rules a unique [`SUPER-` ID](docs/governance.md#add-a-rule).
2. Match each argument's name, direction and type in the
   [designer view model](tests/Super.TestFixtures/ViewModels/WriteMessageViewModel.cs). Register the
   activity and view model in the package's [ActivitiesMetadata.json](tests/Super.TestFixtures/Resources/ActivitiesMetadata.json),
   including the display name, category and a distinct SVG icon. Describe each activity
   and property and set designer tooltips for all inputs and outputs. For a generic
   activity such as [Poll Until](src/Super.Activities/Resources/ActivitiesMetadata.json),
   also register a `DefaultArgumentType`.
3. Add a [package reference page](docs/package-docs.md) with placement, analyzer rules
   and a minimal XAML example. Pack and check the archive.
4. Test execution in a workflow and [verify designer binding](tests/Super.AppInsights.Activities.Tests/DesignerTests.cs).
   For a new package, follow the [package checklist](AGENTS.md#add-a-package) and
   [naming and Marketplace requirements](docs/package-identity.md).

### Add an extension

To build an observer or sink without UiPath dependencies, reference only
`M.Super.Extensions.Abstractions` as in the [sample](tests/Super.ContractSample). Start with
the [extension contracts and migration guide](docs/extension-contracts.md). Review the
[versioning policy](docs/versioning.md) before changing any of these contracts.

For access to live workflow objects, reference `M.Super.Extensions`.
Implement [IActivityExtension](src/Super.Extensions/IActivityExtension.cs) in a public concrete
class with a public parameterless constructor. Give it a stable, unique name. Declare the class
in its own assembly as in [AppInsights.cs](src/Super.AppInsights.Activities/AppInsights.cs).
For [automatic discovery](README.md#how-super-finds-extensions), add the package as a direct
dependency of the UiPath project.

By default the dispatcher calls `AppliesTo` for every activity state record. Implement
[IStaticActivityFilter](src/Super.Extensions/IStaticActivityFilter.cs) if the answer depends
only on the activity definition, for example `activity is Sequence`. The dispatcher then
reuses both matches and exclusions across loop iterations. A new run or the first Super
Initialize binding starts a fresh cache. Failed checks follow the usual retry and failure
threshold rules. Keep the default for filters that depend on changing state.

For [optional workflow events](docs/workflow-events.md), implement `IWorkflowEventExtension`.
Declare only the categories you consume. Include the **Additional events** selections in
your package instructions for Studio users. Keep exception messages out of logs.

Keep state per run and callbacks short. Implement `OnActivityStarted` and `OnActivityClosed`.
Use [runtime timestamps](docs/workflow-events.md#timing-and-order) when measuring elapsed time.
Tracking records can arrive
[after the activity body runs](tests/Super.Extensions.Tests/CallbackTimingTests.cs).
Read [job identity](docs/run-context.md) from `context.Run`. For background diagnostics,
call `SuperExtensions.CaptureLogger()` in the extension constructor
during discovery. Keep the returned delegate with that run. It writes to the activating
Robot while available and cannot redirect late warnings to another job.
If any extension requests argument capture, every applicable extension on that dispatcher can
see redacted string snapshots. Follow the [capture and redaction rules](docs/telemetry-capture.md)
and test what leaves the process using synthetic data.
Use [activity rules](docs/activity-rules.md) for per-activity settings. Read `context.Settings`
and check `ShouldEmit(context.State)` before exporting an individual activity event.
For network or disk delivery, follow the [bounded sink guide](docs/sink-delivery.md).
Format and redact before calling `SinkPipeline.TryEnqueue` inside `OnActivityClosed`.
All sinks then share one [volume decision](docs/volume-control.md) per activity. At the
root, request `context.FlushOnCompletion` even if the root event is hidden. Dispose
the pipeline with the extension. Choose a stable, public `SinkOptions.DiagnosticName`.
Use [Get Super Status](docs/diagnostics.md) to verify each run's counts for successful
exports, queue drops and failed batches.

A trace exporter in this repository implements the internal
[ISpanSink](src/Super.Extensions/SpanRecord.cs) instead. It receives each finished span with its
final parent, after the volume decision. Follow the
[OpenTelemetry extension](src/Super.OpenTelemetry.Activities/OpenTelemetryExtension.cs).

## Submit a pull request

Work on a branch and open a focused pull request against `main`. Link the issue, explain the
user-visible change and record the commands you ran. Add a regression test for a fix. For new
behavior, cover success, failure and disabled settings where relevant. [CI](.github/workflows/ci.yml)
checks activity tests and the [coverage floor](tests/coverage-floor.txt) on Windows and Linux
with .NET 8 and 10. Identify any [Studio or Robot checks](docs/robot-compatibility.md) separately.

For new or changed cryptography, follow the [rules](docs/security/cryptography.md#rules) and update the
inventory on that page. `python3 -B tools/release-checks/crypto.py` prints the rows that need a change.

Security reviewers read one page for each package in the [security review pack](docs/security/README.md). Update
that page when you add or change a destination, a field that leaves the machine, a local file, a secret, a permission
or what happens on failure. A new package needs a new page. `python3 -B tools/release-checks/security_pack.py` prints its outline.

Update the relevant docs and include a short changelog entry in the pull request for users.
Follow the [versioning and deprecation policy](docs/versioning.md) for public APIs.
Each package has its own `README.md`, `CHANGELOG.md` and `THIRD-PARTY-NOTICES` in its project
directory. Refresh dependency notices after a locked restore with
`python3 -B tools/release-checks/notices.py --write`. Review the diff before committing it.
For breaking changes, describe the migration and update the affected project's
[`PackageReleaseNotes`](src/Super.AppInsights.Activities/Super.AppInsights.Activities.csproj).

## Releases

Only the [release workflow](.github/workflows/release.yml) publishes these packages to NuGet.org.
Use local feeds for development. Keep the CI archives, dependency inventory and verified
[release attestations](SECURITY.md#verify-a-release) together.

List each package and its direct NuGet dependencies on sibling packages in [release.json](.github/release.json).
The CLI has an empty list because it bundles the Core and Abstractions assemblies.
After adding a package or project reference, run `python3 -B tools/release-checks/manifest.py --write`
and commit the generated workflow changes. Choose a descriptive pull request title for the release notes.

Release a changed dependency before its consumers. Publish Abstractions, Core, Extensions
and App Insights in that order. Confirm each dependency is listed on NuGet before separately tagging its
consumer. A change anywhere in the pinned project directory blocks a separate consumer release.
For coordinated updates, use a
[release train](CLAUDE.md#release-trains). It builds the reviewed versions from one commit,
waits for approval, then publishes in dependency order. To preview changes without publishing,
choose **Release → Run workflow → train** and leave **Publish** unchecked.
