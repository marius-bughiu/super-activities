# Package identity and Marketplace readiness

**Accepted 2026-12-22 for [ENG-10](https://github.com/marius-bughiu/super-activities/issues/81).**

Keep `M.Super.*` for the whole family. Preserve all three published IDs, assemblies and
XAML namespaces. Prefix reservation is deferred. Silver is the first Marketplace target.

## Choosing an ID

| Option | Cost to consumers and maintainers | Reservation outlook |
| --- | --- | --- |
| Keep `M.Super.*` | Existing projects restore the same IDs. One discovery convention and one tag family cover new packages. | The full family has three published examples from one owner. The owner's initial and a common word make attribution weaker. |
| Rename everything to `MariusBughiu.Super.*` | Change project dependencies, locks, feeds, templates, tag history handling and discovery. Keeping the DLLs would help XAML compatibility but two IDs could supply the same assembly. | More distinctive and closer to the owner profile. No guarantee of acceptance. |
| Use the longer prefix only for new IDs | Existing projects keep working. New adopters must recognize two families and maintainers must support both in release and discovery code. | A reservation on the new family would leave the original IDs outside its protection. |

The continuity of one published family outweighs the uncertain benefit of a rename.
Use these rules for the [package map](../ROADMAP.md#package-map) and new proposals.

- Use `M.Super.<Feature>.Activities` for an activity package and
  `M.Super.<Feature>.<Provider>.Activities` for a provider, for example
  `M.Super.Messaging.Kafka.Activities`. Keep `M.Super.Activities` for [standalone building blocks](activities-charter.md).
  Use PascalCase segments and retain existing acronym casing such as `OData`.
  Keep IDs unique ignoring case and within [NuGet's 100-character limit](https://learn.microsoft.com/en-us/nuget/reference/nuspec#id).
- `M.Super.Extensions` keeps its historical ID even though it contains Super Initialize.
  The [contract library](extension-contracts.md) `M.Super.Extensions.Abstractions`
  supplies `Super.Extensions.Abstractions.dll` with no UiPath dependency, activities or
  designer metadata. The [shared client](orchestrator-client.md) `M.Super.Extensions.Core`
  supplies `Super.Extensions.Core.dll` and depends only on Abstractions.
  The unreleased [.NET tool](cli.md) `M.Super.Cli` uses the command
  `super`. It and the proposed template pack `M.Super.Templates` omit the activity suffix.
- Drop only `M.` for the project directory, project name and assembly. For example,
  `M.Super.AppInsights.Activities` supplies `Super.AppInsights.Activities.dll`.
  Keep existing CLR namespaces, including those in [XAML](../tests/Super.AppInsights.Activities.Tests/Workflows/VisualBasicCatch.xaml).
  A Studio category change leaves those namespaces and Project Settings keys intact.
- For new shared telemetry names use `io.github.marius_bughiu.super.` followed by the
  signal-specific name. This uses the project's GitHub owner in
  [reverse-domain style with snake_case segments](https://opentelemetry.io/docs/specs/semconv/general/attribute-naming/).
  [#7](https://github.com/marius-bughiu/super-activities/issues/7) owns the schema and mappings.
  Keep standard OpenTelemetry names, existing instrumentation scopes and the
  [legacy event contract](app-insights-connection.md#legacy-events) separate. Reserve `uipath.*` for UiPath.

After a locked restore, run `python3 tools/release-checks/test-package-ids.py` from the repository root.
It checks the roadmap, projects, assembly names and tag prefixes. Follow the
[new package checklist](../AGENTS.md#add-a-package) to add a releasable project.

## Ownership and release controls

The [public registry search](https://azuresearch-usnc.nuget.org/query?q=M.Super.&prerelease=true&semVerLevel=2.0.0&take=100)
on 2026-12-22 returned three listed `M.Super.` IDs. All were 1.0.1, owned by
[`marius.bughiu`](https://www.nuget.org/profiles/marius.bughiu), with
[`verified` false](https://learn.microsoft.com/en-us/nuget/api/search-query-service-resource).
Each had a different assembly name as author and no project URL. Search misses unlisted
packages and does not establish that a proposed ID is available.

**Reservation deferred.** No application was sent. The [NuGet criteria](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation#id-prefix-reservation-criteria)
discourage very short or generic prefixes and ask for clear ownership. `M.*` is too broad.
Even for `M.Super.*` the current Gallery pages provide inconsistent author evidence.
After [#82](https://github.com/marius-bughiu/super-activities/issues/82) publishes consistent
author, repository and project links, recheck the Gallery. The owner can then
[request](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation#id-prefix-reservation-application-process)
the full `M.Super.*` prefix for `marius.bughiu` from `account@nuget.org`, with links to
the published packages and the repository and an explanation of the risk of mistaken identity.
Request exclusive protection without delegation. Record the outcome in
[#187](https://github.com/marius-bughiu/super-activities/issues/187).

Until then, and if declined, check the exact ID and Gallery owner before recommending a
package. Check each new ID against the registry before its first publication. If another
owner already uses it, choose a distinct feature name and update the roadmap before release.
Previously published third-party IDs can survive a later reservation.

[Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)
applies to the selected NuGet owner. There is no package glob to change there.
GitHub protects `M.Super.*-v*` tags and restricts the `nuget-publish` environment to them.
The [release workflow](../.github/workflows/release.yml) accepts only enumerated IDs and
uses the full package ID plus `-v` as its MinVer prefix. The [manifest](../.github/release.json)
drives the allow-list and [dependency ordering](../CLAUDE.md#release-trains).

## Upgrading existing projects

Keep the current dependency IDs. For the [registration change](../README.md#how-super-finds-extensions),
publish Abstractions, Core, Extensions and App Insights in that order. Upgrade Extensions and
App Insights together and keep App Insights a direct project dependency. NuGet restores
both Core and Abstractions through Extensions. [Discovery](../src/Super.Extensions/ExtensionDiscovery.cs)
strips `M.` only from this family and resolves a declared extension by assembly name.
Replace the [1.0.1 Write Message sample](activities-charter.md#migrating-from-101) before
upgrading the standalone package. No ID is deprecated by this decision.

If a later rename becomes necessary, first teach discovery and release tooling both mappings,
preserve the DLL and XAML identities, and test restore and execution with each ID separately.
Publish the replacement, verify it in Studio and document the dependency swap and rollback.
Remove the old reference before adding the replacement so two packages cannot supply the
same DLL. Then [deprecate the old ID with the alternate ID and version](https://learn.microsoft.com/en-us/nuget/nuget-org/deprecate-packages).
Keep old versions restorable. NuGet [does not support permanent deletion](https://learn.microsoft.com/en-us/nuget/nuget-org/policies/deleting-packages).

## Studio and Marketplace

Target the Studio Activities panel hierarchy **Marius Bughiu → Super → Feature**.
Use **Extensions**, **App Insights**, **Audit**, **Banking**, **Building Blocks**, **Calendar**, **Coding Agents**,
**Configuration**, **Coordination**, **Data Files**, **Data Protection**, **Diagnostics**, **EDI**, **Governance**, **Guardrails**,
**HTTP**, **JSON**, **MCP**, **Messaging**, **OpenTelemetry**, **Security**, **Security Operations** and **Testing** as feature labels.
The current categories are flat. Implement the category metadata with the descriptions
and icons in [#82](https://github.com/marius-bughiu/super-activities/issues/82) and verify
the rendered hierarchy in Studio. Keep the `SUPER-` analyzer prefix.

The following checklist compares the 2026-12-22 source build with the
[development guidelines](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/development-guidelines),
[quality standards](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/publishing-guidelines-standards-for-quality-content)
and [Silver review](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/silver-certified).
Each row needs evidence for the exact release candidate. The first proposed listing is
App Insights, with Extensions, Core and Abstractions installed alongside it. Confirm
that these dependencies are acceptable before submitting. The individual publisher ID rule
precludes a standalone Extensions listing under its current name unless UiPath grants an exception.

| Check | M.Super.Extensions | M.Super.AppInsights.Activities | M.Super.Activities |
| --- | --- | --- | --- |
| ID, owner and listing | Document the runtime dependency and individual publisher ID exception. | ID ends in `.Activities`. Verify authority to use third-party names in listing text. | ID fits. Defer listing until the first real activity ships. |
| Version, author, tags, description and icon | Verify publisher, links, summary and PNG. | Verify publisher, links, summary and PNG. | Verify the descriptions of Retry With Backoff, Poll Until, Validate Arguments, Validate Data Table and the template activities, author and tags. |
| Activity and property help | Check distinct icons, optional identity inputs and the Status output. | Shared icon and two property tooltips present. Test expression and dictionary editing. | Supply descriptions, tooltips and icons for every new activity and argument. |
| At least one output per activity | [Get Super Status](../src/Super.Extensions/Documentation/activities/GetSuperStatus.md) and Check Super Connections have a Status output. The [trace activities](trace-context.md) have text or Boolean outputs. Super Initialize has none. | None today. Assess an optional local submission result without promising delivery. | Check Attempts and Last Exception after recovery. Check Result, Attempts, Elapsed and Timed Out after a wait. Check Is Valid, Errors, Valid Rows and Error Rows after a validation. Check Result after a template. |
| License and acceptance | MIT expression present. Acceptance off. Review ViewModels terms. | MIT expression present. Acceptance off. Review SDK and ViewModels terms. | MIT expression present. Acceptance off. Review new dependencies. |
| Exact dependencies | Verify the Core and Abstractions pins and restore ViewModels from Official. | Verify Extensions, its transitive dependencies and the external packages together. | Verify ViewModels and the absence of other Super packages. |
| Guide, demo and media | Show first placement, rules, discovery and the runtime log. | Show setup, synthetic events, p95 query, disabled mode and connection failures. | Show standalone use without Super Initialize and the sample migration. |
| Security evidence | Document discovery, capture defaults, redaction limits and tests. | Include destination, identity, retry storage, filtering and cleanup evidence. | Include a dependency inventory and the activity's data handling. |
| Functionality on current stable Studio | Verify designer, analyzer, run, debug and reload. | Verify designer, Robot SDK binding and Azure ingestion. | Verify designer and execution without Extensions. |

For `M.Super.Json.Activities`, verify the standalone [Validate JSON Schema](../src/Super.Json.Activities)
designer, the Is Valid and Errors outputs, and the optional business exception with
`UiPath.System.Activities` installed. Run the [JSON live checks](robot-compatibility.md#json-live-checks). Check the [evaluator dependency](json-schema-engine.md)
and record Windows and cross-platform results before proposing a listing.

For `M.Super.Audit.Activities`, verify the [Get Job Provenance](../src/Super.Audit.Activities)
designer and output with and without a registered sink. Document which package and job
identifiers the sink receives.

For `M.Super.Banking.Activities`, run the [sample](../samples/bank-statement/README.md) with both statements in a Windows and in a
cross-platform project. State the [formats that are not supported](bank-files.md#what-is-not-supported).

For `M.Super.Calendar.Activities`, run the [sample](../samples/sla-deadline/README.md) without
Super Initialize in Windows and cross-platform projects. Compare the results of both holiday
files. Check the eight designers and the variable that holds the calendar.

For `M.Super.Config.Activities`, verify the [configuration activities](configuration-activities.md)
with JSON, YAML and `Config.xlsx`. Check the designer, typed outputs, validation failures
and placement before Super Initialize. Use synthetic values in the demonstration.

For `M.Super.Diagnostics.Activities`, verify **Get Flight Recorder**, **Flush Flight Recorder**
and [**Save Failure Snapshot**](failure-snapshot.md)
in Windows and cross-platform projects. Compare the [recording](flight-recorder.md) after
an explicit flush and after a failure. Check the destination and the data it contains.
Check [**Set Capture Level**](capture-level.md) with a step inside and a step after the scope.
Compare [**Get Run Summary**](run-summary.md) at the end of a workflow with the record that a sink receives.

For `M.Super.Governance.Activities`, verify that Studio
lists its [fifteen rules](security-rules.md) with their parameters, that a finding opens the
activity, and that a policy can change the severity. Check that Studio does not remove the
package as unused in a project with only the rules. Verify [**Get AI Usage Summary**](ai-usage.md) and the
settings under **Super AI Usage** in Windows and cross-platform projects.

For `M.Super.Guardrails.Activities`, verify the [four activities](guardrails.md) with the
network disabled. Check the project settings and confirm that the package restores without
a JSON Schema library. Record the evaluation results and describe examples of missed
injections and false positives.

For `M.Super.Http.Activities`, verify [Get OAuth Token and Clear Token Cache](oauth.md)
with a local test endpoint and synthetic credentials. Check cache reuse and expiry,
confirm that logs omit tokens and document the token type expected by HTTP Request.

For `M.Super.Mcp.Activities`, run the [sample](../samples/mcp-client/README.md) and verify all six designers.
Call a tool that the [allow-list](mcp.md#allow-servers-and-tools) does not name and show the error. State that
the user provides the server and that its texts are not trusted.

For `M.Super.CodingAgents.Activities`, run the [sample](../samples/coding-agents/README.md) with synthetic files and verify both designers.
Ask for more access than the [project setting](coding-agents.md#permit-changes) permits and show the error. State that the user
installs the agent, needs an account with its vendor and must not trust its answer.

For the four messaging packages, run the [dispatcher sample](../samples/messaging-dispatcher/README.md)
with a test broker and synthetic messages. Confirm that an unacknowledged message comes back and that
logs contain no payloads or credentials. The Kafka listing must name the [native library](kafka-client.md)
with its download size, and say that Windows on ARM is not supported.

For `M.Super.OpenTelemetry.Activities`, verify the [live checks](robot-compatibility.md#verify-opentelemetry-traces)
with a test collector. The [activities](custom-spans.md) and those for [metrics](metrics.md) have no outputs, so the output rule above does
not apply. Name the data that leaves the Robot in the listing.

For `M.Super.Siem.Activities`, run the [sample process](../samples/security-events/README.md)
with a private test folder and synthetic values. Confirm that nothing is written before the
operator enables it, that the records match the job and that they contain no input values.
On Windows, register the [event log](event-log.md) with the packaged script, check the start and
end of a job in it and remove the log.

For `M.Super.Coordination.Activities`, verify the [lock](coordination.md),
[step](run-once.md), [rate limit and circuit activities](resilience.md) with two jobs on two robots and a test server. Check the designer, the messages for a busy resource
and the database drivers in a new project. Explain that the user provides the server.

For `M.Super.Data.Activities`, run the [sample](../samples/data-files/README.md) in a Windows and in a
cross-platform project. Check the eleven designers, a file from another program and a YAML file with a
custom tag. State the [unsupported formats](data-files.md#files-of-other-programs).

For `M.Super.DataProtection.Activities`, run the [sample](../samples/data-protection/README.md) with
synthetic values. Check all five designers, a wrong key and the Verbose log. State which data the
detectors miss, and that the package is not FIPS validated.

For `M.Super.Edi.Activities`, run the [sample](../samples/edi-orders/README.md) with its files. Check the seven designers and the two
lists. State that the package has no dictionaries of X12 or EDIFACT and that acknowledgments do not list single errors.

For `M.Super.SecOps.Activities`, run the [sample](../samples/ioc-report/README.md) with the network
disabled. Check the designers of the eight IOC activities and the TLP list. Name the bundled Public Suffix List with its
license, and describe the [known mistakes](ioc-toolkit.md#know-the-mistakes) of the extraction. Check one public server with
**Get Server Certificate** and state the [limits of the certificate check](certificates.md#know-the-limits).

For `M.Super.Testing.Activities`, run the [test cases](../samples/test-cases/README.md) in Studio with the current
UiPath.Testing.Activities. Check the four designers and both project settings. Run RetryOrder once with the test profile off
and confirm that no fault occurs. State that results reach Test Manager only through UiPath's own activities.

For each candidate, also complete these shared checks.

- [ ] Inspect the final manifest. Provide the license link in the listing, retain the MIT
  expression and enable [`PackageRequireLicenseAcceptance`](https://learn.microsoft.com/en-us/nuget/reference/msbuild-targets#pack-target)
  before submission. Verify acceptance in Studio. Publish one artifact per ID and version.
- [ ] Resolve the exact-version requirement. A [bare dependency version is a minimum](https://learn.microsoft.com/en-us/nuget/concepts/package-versioning#version-ranges)
  in NuGet. The source lock file does not pin consumers. Test exact `[x.y.z]` ranges in the
  candidate and check compatibility with sibling upgrades before publishing.
- [ ] Complete [metadata and output review](https://github.com/marius-bughiu/super-activities/issues/82)
  and the [user guide and demo](https://github.com/marius-bughiu/super-activities/issues/80).
  Describe each UiPath product's role, compatibility, prerequisites and limitations.
- [ ] Prepare the [downloadable package and full source ZIP for review](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/select-your-file).
  Check whether the runtime and designer upload split applies to these third-party packages.
  Supply [privacy terms and support details](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/files-and-terms),
  including what telemetry leaves the Robot. Plan for Community Support as an individual publisher.
- [ ] Attach the [dependency review](https://github.com/marius-bughiu/super-activities/issues/6),
  [SBOM and build provenance](https://github.com/marius-bughiu/super-activities/issues/2),
  functional test results and [live Studio and Robot evidence](robot-compatibility.md).
  CLI packaging alone cannot establish compatibility.
- [ ] Record the outcome of UiPath's content, security and functionality reviews. Claim a
  badge only once awarded. [Gold](https://docs.uipath.com/marketplace/automation-cloud/latest/user-guide/gold-certified)
  adds dependency license scrutiny. Acceptance of the ViewModels MSSA remains unverified.
