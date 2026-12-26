# Package versions and compatibility

Each package follows [Semantic Versioning 2.0](https://semver.org/) independently.
MinVer reads `<PackageId>-v<major>.<minor>.<patch>` tags. For example, a release candidate
can use `M.Super.Extensions-v2.0.0-rc.1`. A local feed build is for testing only.

The [Orchestrator API client](orchestrator.md) and HTTP transport ship in
`M.Super.Extensions.Core`, a `net6.0` library with its own `M.Super.Extensions.Core-v` tags.
Its only package dependency is Abstractions. The [design decision](orchestrator-client.md)
describes the boundary between Core and the workflow host.

The standalone [JSON activities](../src/Super.Json.Activities) use `M.Super.Json.Activities-v`
tags. The archive check verifies the [schema evaluator](json-schema-engine.md) version
in the NuGet manifest so consumers restore the same evaluator that the workflow tests use. Check the
query results, difference pointers and [document limits](json-activities.md) for compatibility.

The [Audit activities](../src/Super.Audit.Activities) use `M.Super.Audit.Activities-v` tags
and start at `1.0` without a validation baseline. Release the matching Extensions package first.
Check the provenance record schema and activity outputs for compatibility. The [AI records](ai-audit-records.md)
use the [record schema](telemetry/security/1.2.0.md#compatibility) of the security events. Stored digests of the
[audit trail](audit-trail.md#formats) depend on the canonical form and the signature line, so `super audit verify` must
keep reading every released format.

The standalone [bank file activities](bank-files.md) use `M.Super.Banking.Activities-v` tags and start at `1.0` without a
validation baseline. They need no other Super package. Treat a renamed column, another sign and a changed meaning of a
column as a breaking change. A check that refuses more files belongs in the changelog.

The [business calendar](business-calendar.md) uses `M.Super.Calendar.Activities-v` tags and
starts at `1.0` without a validation baseline. It needs no other Super package. Treat a
different result for the same calendar and input as a breaking change. This includes the
rules for start dates, closing times and clock changes. The archive check allows only the
two reviewed libraries.

The [configuration activities](configuration-activities.md) use `M.Super.Config.Activities-v`
tags and start at `1.0` without a validation baseline. Release the matching Extensions and JSON
packages first. Check file formats, layer precedence and typed conversions for compatibility.

The [flight recorder](flight-recorder.md) uses `M.Super.Diagnostics.Activities-v` tags and
starts at `1.0` without a validation baseline. Release the matching Extensions package first.
Check the recorded fields and the conditions that trigger a write for compatibility.

The [security rules](security-rules.md) use `M.Super.Governance.Activities-v` tags and
start at `1.0` without a validation baseline. Release the matching Extensions package first.
The [lists of AI activities](ai-usage.md#the-lists) have a `version` of their own. A new entry or a changed unit
cost is a minor change, because it changes the counts of a budget. A policy refers to rule IDs, parameter names and default severities, so
review changes to them for compatibility. A new finding from an improved check is a minor change.

The [offline guardrails](guardrails.md) use `M.Super.Guardrails.Activities-v` tags and
start at `1.0` without a validation baseline. Release the matching Extensions package first.
Review changes to the default policy, scoring and verdicts against the evaluation results.

The [OAuth activities](oauth.md) use `M.Super.Http.Activities-v` tags and start at `1.0`
without a validation baseline. Release the matching Extensions package first. Review
changes to token outputs, cache isolation and expiry for compatibility.

The [MCP activities](mcp.md) use `M.Super.Mcp.Activities-v` tags and start at `1.0` without a validation
baseline. Release the matching Extensions package first. Review changes to the format of the allow-list and to
the [supported protocol revisions](mcp-client.md#protocol-revisions) for compatibility. A change that lets a
workflow reach more servers or tools with the same setting is a breaking change.

The [coding agent activities](coding-agents.md) use `M.Super.CodingAgents.Activities-v` tags and start at `1.0` without a validation
baseline. Release the matching Extensions package first. A change that gives an agent more access with the same settings is a
breaking change.

The [messaging activities](messaging.md) use `M.Super.Messaging.Activities-v` tags. The broker packages use
`M.Super.Messaging.Kafka.Activities-v`, `M.Super.Messaging.RabbitMQ.Activities-v` and
`M.Super.Messaging.ServiceBus.Activities-v`. All four start at `1.0` without a validation baseline. Release the
shared package before the broker packages. Packages from other authors can derive from `BrokerConnection` and
`BrokerSession`, so a new member there must be virtual and work without an override. Review changes to
capabilities, settlement, redelivery, dead-letter headers and error codes for compatibility. Before a release,
check the CI job **Integration tests (Kafka and RabbitMQ)** and load the Kafka library on the
[intended Robots](robot-compatibility.md#verify-messaging-on-a-licensed-test-robot).

The [OpenTelemetry exporter](opentelemetry.md) uses `M.Super.OpenTelemetry.Activities-v` tags and
starts at `1.0` without a validation baseline. Release the matching Extensions package first, because
it supplies the span tree. Check setting names, their variables, the span fields, the
[metric names](telemetry/1.2.0.md#metrics), the [log records](telemetry/1.2.0.md#log-messages) and the [activities](custom-spans.md) for compatibility.
Check that the archive depends on Extensions and the designer library only, without an OpenTelemetry, protobuf or
DiagnosticSource package. Send the [sample](../samples/opentelemetry/README.md) to a test collector.

The [security events](security-events.md) use `M.Super.Siem.Activities-v` tags and start at
`1.0` without a validation baseline. Release the matching Extensions package first. The
[record schema](telemetry/security/1.2.0.md#compatibility) has its own version. Treat a type
that is removed from the default activity map or gets another event as a breaking change.
The [IDs, levels and field order](event-log.md#events) of the Windows events, the name of the log and
the ETW provider never change after a release. Before a release, check **Test Security Sink** and
the record of one classified step, and confirm that a disabled forwarder writes nothing.
The [Orchestrator events](orchestrator-events.md) keep their `security.id` and the format of the checkpoint. A change of
either makes a new version repeat events or refuse the checkpoint.
The standalone [coordination activities](coordination.md) for locks, [steps that run once](run-once.md) and [rate limits and circuit breakers](resilience.md) use `M.Super.Coordination.Activities-v`
tags and start at `1.0` without a validation baseline. They need no other Super package. Jobs
with different versions share locks, finished steps, limits and circuits, so keep the [stored names](coordination-stores.md#what-each-server-stores)
and their meaning. Record the [open Robot checks](robot-compatibility.md#check-the-coordination-activities)
before the first release.

The standalone [data file activities](data-files.md) use `M.Super.Data.Activities-v` tags and start at
`1.0` without a validation baseline. They need no other Super package. Files outlive versions, so every
version must read the files and the `super.data.types` property of older ones. A different stored type
for the same DataTable column is a breaking change, because it changes the schema for other programs.

The [data protection activities](data-protection.md) use `M.Super.DataProtection.Activities-v` tags and
start at `1.0` without a validation baseline. Release the matching Abstractions package first.
Stored [tokens](token-format.md) and hashes depend on the code, so an existing test vector must
never change. A new token format gets a new prefix, and the old one stays readable. A detector
that finds more or less text changes the result of Redact Text and belongs in the changelog.

The standalone [EDI activities](edi.md) use `M.Super.Edi.Activities-v` tags and start at `1.0` without a validation baseline. They
need no other Super package. Users store maps and JSON texts, so every version must read those of older versions and
write the same EDI text from them. A new check that adds an issue can stop a workflow. Name it in the changelog.

The standalone [IOC activities](ioc-toolkit.md) use `M.Super.SecOps.Activities-v` tags and start at
`1.0` without a validation baseline. They need no other Super package. Workflows store normalized
values and compare them later, so treat a different normalized form of the same input as a breaking
change. A better extraction or a newer Public Suffix List is a minor change. Name it in the changelog.
A new value of `CertificateProblems` for the [certificate activities](certificates.md) is a minor change too.

The [testing activities](testing-activities.md) use `M.Super.Testing.Activities-v` tags and start at `1.0`
without a validation baseline. Release the matching Extensions and JSON packages first. Test results depend on the
comparison rules, the file format of a snapshot and the text of a scrubbed value, so treat a change that makes an equal pair
different as breaking. Inject Fault must stay off by default.

The unreleased [Super CLI](cli.md) uses its own `M.Super.Cli-v` tags. It bundles Core and
Abstractions in a .NET 10 tool with the command `super`. Check command names, arguments, exit codes and
JSON reports for compatibility when reviewing a change.

## What changes a version

| Change | Release |
| --- | --- |
| A compatible fix or documentation correction | Patch |
| A backward-compatible activity, optional property or API | Minor |
| A removed or renamed public API, incompatible XAML, changed required input or incompatible behavior | Major |

Preserve fully qualified activity names, argument names, types, settings keys and defaults
across compatible releases. Review persisted workflows, analyzer defaults, argument capture
and event contracts explicitly. Binary checks cannot establish compatibility for these.
[Telemetry schema versions](telemetry/1.2.0.md#stability-and-changelog) evolve separately.

Mark a deprecated public API with `Obsolete` and name the replacement. Keep it usable for at
least one stable minor release with migration instructions before removal in a later major.
An urgent safety fix can shorten this window. Explain the reason, affected versions and
safe migration in the release notes. For a deprecated NuGet package, keep it listed,
identify the replacement and verify the deprecation on the Gallery and during restore.
Follow [SECURITY.md](../SECURITY.md) for private reports and supported releases.

### Internal members that sibling packages use

Some packages call internal members of Extensions or Core. `InternalsVisibleTo` in the project file
names those packages. Each package has its own version, and NuGet can combine an older package with a
newer Extensions. A renamed member then fails at run time with a `MissingMethodException`.

- Within a major version, change these members only as you would change a public API. Do not rename,
  move or remove them. Give each new interface member a default body.
- The API analyzer and package validation do not check internal members. Look for callers in the
  sibling packages before you change one. The span contract in
  [SpanRecord](../src/Super.Extensions/SpanRecord.cs) is an example.
- Use the public API where it is enough. Add a package to `InternalsVisibleTo` only if it is not.

## Observer and sink compatibility

[M.Super.Extensions.Abstractions](extension-contracts.md) targets `net6.0` and uses only .NET
runtime libraries. The Extensions 2.x migration starts with Abstractions 1.x. Keep the existing
`IActivityExtension` slots and the observer adapter available through at least the first stable
minor after 2.0. Any future removal of a stable interface follows the major-release rule above.
The runtime forwards the five moved types. Deploy both portable DLLs alongside the runtime.

The observer APIs carry [Experimental](https://learn.microsoft.com/en-us/dotnet/fundamentals/runtime-libraries/system-diagnostics-codeanalysis-experimentalattribute)
with diagnostic `SUPEREXP001`. Changes to this marked surface can ship in a minor release while
it is experimental. Document any migration in the package changelog and update the API ledger.
Keep patches compatible. After the marker is removed, the normal deprecation window applies.
The existing sink contract and forwarded types remain outside this opt-in.

CI exercises the runtime on .NET 8 and 10. The .NET 6 target supports older hosts, but .NET 6
itself is out of support. See the [Robot matrix](robot-compatibility.md) for what has actually
run in Studio, on a Robot or in a portable test host. Project restore and host tests do not
establish support for a particular licensed executor.

## Transition from 1.0.1

The current development line introduces this policy while preparing existing breaking
changes for 2.0. The compatibility exceptions below predate the deprecation window.
The three libraries published at 1.0.1 have an explicit 2.0 release floor. Release Abstractions,
Core, Extensions and App Insights in that order. Test the four together. Verify the
standalone [Retry With Backoff](../tools/robot-checks/retry/README.md),
[Poll Until](../tools/robot-checks/poll/README.md),
[validation](../tools/robot-checks/validate/README.md) and
[template](../tools/robot-checks/template/README.md) activities separately before release.

| Package | Intentional differences from the published baseline | Migration |
| --- | --- | --- |
| [Extensions](../src/Super.Extensions/CHANGELOG.md) | Global registration and clearing methods, host and settings setters | Supply a registry per workflow and read the scoped run context. |
| [App Insights](../src/Super.AppInsights.Activities/CHANGELOG.md) | Two registration methods and the classic SDK constructor. The custom event per activity is off by default. | Create the extension for the run and use the new sink interface for custom delivery. Set [Legacy events](app-insights-transactions.md#move-from-the-events-of-version-1) until your queries use requests and dependencies. |
| [Activities](../src/Super.Activities/CHANGELOG.md) | Write Message and its view model | Replace uses with Write Line or Log Message before upgrading. |

## Reviewing the API

1. Keep XML documentation on public members. Missing documentation (CS1591) and unrecorded
   additions or removals (RS0016 and RS0017) fail compilation. Give each activity an original
   SVG, an accurate description and help for each designer property.
2. Keep the last published signatures in `PublicAPI.Shipped.txt`. Review new signatures in
   `PublicAPI.Unshipped.txt` with nullable annotations enabled. The
   [Roslyn analyzer](https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/PublicApiAnalyzers/PublicApiAnalyzers.Help.md)
   provides code fixes. For an approved removal, prefix the old signature in the unshipped
   file with `*REMOVED*`. Describe the replacement in that project's changelog.
3. [Package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/package-validation/baseline-version-validator)
   independently compares the built assembly with the actual prior stable package.
   For an intentional major break, review each failing member. Use a narrowly targeted
   `CompatibilitySuppressions.<baseline>.xml` with `IsBaselineSuppression` set to true.
   The 1.0.1 exceptions apply only to that version. Keep unrelated failures visible.
4. After a stable release, reconcile the signatures shipped by that tag with the current
   branch, removing retired entries and keeping later work unshipped. Update the project's
   `PackageValidationBaselineVersion` for local builds. For a first release omit that
   property until the package is listed. Refresh the migration notes for the next release.

## Building the release notes

Edit `src/<Assembly>/CHANGELOG.md` for user-facing changes and migration steps. Include any
shared changes relevant to that package. For changes to [shared source](../src/Shared),
review the changelogs for both Extensions and the CLI. For a subfolder, review those of the
[packages that compile it](../tools/release-checks/release.py). When either bundled library changes,
review the CLI changelog too. CI and release jobs fetch full history and run
[package_history.py](../tools/release-checks/package_history.py) **before restore**. For each
project it finds the highest reachable stable version for its tag prefix, excluding tags
on the commit being built. Several packages can share that commit before any of them
are available on NuGet. It appends non-merge commit subjects touching that project's directory since
that version. No other package's commit list is included. A missing baseline for an existing
package fails the job.

With `SuperPackageHistory=true`, restore uses those versions for SDK package downloads.
Pack embeds the generated changelog and sets the same text in the manifest. The release
job reads the verified text from the archive and passes it to GitHub via `--notes-file`.
Local builds use the recorded project version and the curated notes by default.

To reproduce CI from a full clone in Bash, run the following in a fresh shell. Select a
fresh output directory for each build.

```sh
export SuperPackageHistory=true CI=true
python3 -B tools/release-checks/package_history.py
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet test -c Release --no-restore
python3 -B -m unittest discover tools/release-checks
dotnet pack -c Release --no-restore -o artifacts/review
python3 -B tools/release-checks/package_history.py --check artifacts/review
python3 -B tools/release-checks/check-docs.py artifacts/review
python3 -B tools/release-checks/check-readmes.py artifacts/review
python3 -B tools/release-checks/notices.py --packages artifacts/review
for file in artifacts/review/*.nupkg; do
  dotnet tools/ReleaseTools/bin/Release/net10.0/ReleaseTools.dll verify-symbols "$file" "$(git rev-parse HEAD)"
done
```

For `M.Super.Cli`, [check-docs.py](../tools/release-checks/check-docs.py) checks the
`super` command and the exact list of DLLs under `tools/net10.0/any/`. Three are from this
repository, and the others are the NuGet libraries that `super deps audit` uses and those for [Azure sign-in and MCP](trace-command.md#why-these-libraries). The release checks verify
the XML documentation of each of the three and match each installed PDB to the copy in the
`.snupkg`. The inventory records every DLL by hash and names the bundled packages. All libraries keep their
assemblies under `lib/net6.0/`. Only activity packages have Studio pages under `content/docs/`.

The [notice generator](../tools/release-checks/notices.py) uses the standard restore's
runtime dependency graph. Regenerate with `--write` after dependency changes and review
the result. The inventory includes transitive dependencies and excludes private build tools,
host references and sibling packages. Review published license terms before redistribution.
A tool ships its libraries, so its notices also hold their license and notice files. For a library
whose package has no license file, add the text to `BUNDLED-NOTICES` in the project directory.
The check names each library without one.

## Symbols and publication

Open the package with its sibling `.snupkg` in NuGet Package Explorer. Check that the portable
PDB matches the DLL and Source Link resolves to the release commit. The build checks these
identities, the PDB checksum and the repository URL. It verifies each document checksum
against the Git blob at the release commit or the decoded embedded source. See
[Source Link](https://learn.microsoft.com/en-us/dotnet/standard/library-guidance/sourcelink)
and [NuGet symbol packages](https://learn.microsoft.com/en-us/nuget/create-packages/symbol-packages-snupkg).

Run the [release dry run](../CLAUDE.md#workflows) to inspect the two packages and release
notes. A real release uses NuGet v3 to send adjacent symbol files with the primary package.
On the first publication verify trusted publishing accepted both uploads, confirm symbol
indexing, step into the exact tagged source, check the package's own README image and links
on nuget.org, and compare the GitHub release text with the packaged changelog. A successful
dry run cannot establish those external outcomes.
