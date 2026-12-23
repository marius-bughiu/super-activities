# Working on Super Activities

## Build and test

Run the [clean build and test commands](CONTRIBUTING.md#build-and-test) from the repository root.
Use the [PR checklist](.github/pull_request_template.md) for ordinary changes.
Report suspected vulnerabilities [privately](SECURITY.md).

Add a regression test for each fix. Exercise success, failure and disabled paths where applicable.
Keep the [coverage floor](tests/coverage-floor.txt) intact on [both runtimes and OSes](.github/workflows/ci.yml).
For changes to [private workflow hooks](src/Super.Extensions/LiveExecutionHook.cs), update
[contract tests](tests/Super.Extensions.Tests/WorkflowContractTests.cs) and distinguish in-process
results from [live Robot evidence](docs/robot-compatibility.md).
Review the [workflow fixtures and expected events](tests/Super.AppInsights.Activities.Tests/Workflows/README.md)
when changing discovery, tracking or export.
Check the [dispatch allocation budget](bench/README.md) with
`python3 -B bench/run.py --dispatch-only` for framework changes.
For new or changed cryptography, follow the [rules](docs/security/cryptography.md#rules), update the
inventory on that page and run `python3 -B tools/release-checks/crypto.py`.

## Add an activity

Follow [activity and analyzer naming, registration and designer conventions](CONTRIBUTING.md#add-an-activity).
For standalone activities, follow the [package charter](docs/activities-charter.md).
Keep test activities in [Super.TestFixtures](tests/Super.TestFixtures).
Add [package documentation](docs/package-docs.md) under the project's `Documentation/`.
Verify generated pages in the packed archive with `python3 tools/release-checks/check-docs.py artifacts`.
Test [execution](tests/Super.Extensions.Tests/ExtensionFrameworkTests.cs) and
[designer activation and binding](tests/Super.AppInsights.Activities.Tests/DesignerTests.cs).

## Add an analyzer rule

Follow [the rule checklist](docs/governance.md#add-a-rule). List each ID in
[rules.json](docs/rules.json), which the [registry test](tests/Super.AppInsights.Activities.Tests/RuleRegistryTests.cs)
compares with all packages. Put checks that need no Super settings in
[Super.Governance.Activities](src/Super.Governance.Activities) and add an unsafe and a safe
example to its [VB and C# fixtures](tests/Super.Governance.Activities.Tests/Fixtures).
Never put a matched value into a message. Test the rule with the UiPath CLI through
[rules.py](tools/robot-checks/rules.py) and [measure the false positives](docs/security-rules.md#results-on-public-samples).

## Add an extension

- Follow the [extension authoring guide](CONTRIBUTING.md#add-an-extension).
  Keep portable [observer and sink contracts](docs/extension-contracts.md) in
  [Abstractions](src/Super.Extensions.Abstractions) free of UiPath and designer dependencies.
  Keep portable Orchestrator reads and [outbound HTTP](docs/outbound-http.md) in
  [Core](src/Super.Extensions.Core). Put executor feature checks in the
  [Robot adapter](src/Super.Extensions/SuperExtensions.Orchestrator.cs).
  The [Extensions framework](src/Super.Extensions/SuperAttacher.cs) attaches a dispatcher per workflow.
  [Discovery](src/Super.Extensions/ExtensionDiscovery.cs) resolves direct project dependencies through
  the host. Self-hosted callers
  can [pass instances directly](src/Super.Extensions/SuperExtensions.Runtime.cs).
- Follow the [Application Insights sink](src/Super.AppInsights.Activities/AppInsightsActivityExtension.cs).
  Keep state per run. [OnActivityStarted can follow the activity body](tests/Super.Extensions.Tests/CallbackTimingTests.cs).
  The [dispatcher](src/Super.Extensions/ExtensionDispatchTrackingParticipant.cs) isolates exceptions
  from `AppliesTo` and both callbacks. Keep callbacks bounded.
- Submit automatic events with `SinkPipeline.TryEnqueue` in `OnActivityClosed` for
  [shared volume controls](docs/volume-control.md). Request `context.FlushOnCompletion`
  even on hidden roots. Test both default selection and immediate submission.
- Use a stable public `SinkOptions.DiagnosticName` for [per-run counters](docs/sink-delivery.md#identify-a-sink-in-diagnostics).
  Check [diagnostics](docs/diagnostics.md) for cross-run leakage and repeated warnings.
- One capture opt-in can expose [redacted string snapshots](src/Super.Extensions/IActivityExtension.cs)
  to every applicable extension. Apply the run's [redaction rules](docs/telemetry-capture.md) to
  additional data before export. Test [discovery and concurrent runs](tests/Super.Extensions.Tests/ProjectDiscoveryTests.cs),
  [callback failures](tests/Super.Extensions.Tests/FailureIsolationTests.cs) and
  [telemetry filtering](tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs).

## Add a package

Use the [package identity rules](docs/package-identity.md) and mark the ID as Existing in the
[roadmap package map](ROADMAP.md#package-map) when the project becomes packable. Update the counts.
Run `python3 tools/release-checks/test-package-ids.py`
after restore to check the evaluated project names and tag prefixes.

1. Follow [Super.Activities.csproj](src/Super.Activities/Super.Activities.csproj). For ID
   `M.Super.X.Activities`, use `src/Super.X.Activities/Super.X.Activities.csproj`, target `net6.0`
   and set `MinVerTagPrefix` to `M.Super.X.Activities-v`. Keep [nullable enabled](Directory.Build.props)
   and host runtime references private. For activity packages, add the [runtime and designer references](tests/Super.TestFixtures/Super.TestFixtures.csproj).
   Embed `Resources/ActivitiesMetadata.json` and a distinct SVG under `Resources/Icons` for each activity.
   Match its filename in `IconKey` and document every property in the CLR description and designer tooltip.
   [Shared targets](Directory.Build.targets) supply MinVer and the NuGet icon. Follow the
   [API and release policy](docs/versioning.md) for the public API files, project README,
   changelog, notices and validation baseline. Omit the baseline version for an unpublished package.
2. Add projects to [super-activities.slnx](super-activities.slnx). Update [central versions](Directory.Packages.props)
   and [feed mappings](nuget.config) as needed. [Regenerate and commit affected packages.lock.json files](CLAUDE.md#restoring-and-updating-dependencies).
3. For activity packages, follow the [xUnit test project](tests/Super.AppInsights.Activities.Tests/Super.AppInsights.Activities.Tests.csproj)
   for both test targets and direct host dependencies. Include `System.Activities.Metadata` in the
   test project for designer initialization. Add each assembly to the
   [metadata tests](tests/Super.AppInsights.Activities.Tests/MetadataTests.cs) with a project reference.
   Add new activity suites to [CI](.github/workflows/ci.yml),
   the [coverage checker](tools/coverage/check.py) and the [local example](CLAUDE.md#runtime-compatibility-and-coverage).
4. Add the package ID and its direct sibling dependencies to [release.json](.github/release.json).
   Run `python3 -B tools/release-checks/manifest.py --write` to update the workflow, then run
   [tag tests](tools/release-checks/test-tags.sh) and the [train preview](CLAUDE.md#release-trains).
   Shared targets apply the [dependency pins](CLAUDE.md#cross-package-dependency-important).
5. Update [README packages](README.md#packages), the [project map](CONTRIBUTING.md#find-the-right-project),
   [roadmap package map](ROADMAP.md#package-map), [supported releases](SECURITY.md#supported-versions)
   and [package and tag tables](CLAUDE.md#packages). Verify the [owner's existing NuGet trusted publishing
   policy](CLAUDE.md#one-time-setup-already-required-for-publishing) and [GitHub release controls](tools/release-checks/check-settings.sh).
   Use the [manual dry run](CLAUDE.md#workflows) to verify packaging without publishing.
   For libraries bundled in [the CLI](docs/cli.md), check the package list in
   [manifest.py](tools/release-checks/manifest.py) and verify the installed DLLs
   against the feed with [inject.py](tools/robot-checks/inject.py).
