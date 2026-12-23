# Studio package reference

Open `.local/docs/packages/<PackageId>/overview.md` in a restored Studio Desktop project.
The links stay within the package. [Studio 2025.10.16](https://docs.uipath.com/studio/standalone/2025.10/release-notes/2025-10-16)
introduced the copy from `content/docs/`. The [2026.10 project guide](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects)
describes the version manifest. The layout follows the [UiPath RPA skill](https://github.com/UiPath/skills/tree/main/skills/uipath-rpa)
and [System activity reference pages](https://docs.uipath.com/activities/other/latest/workflow/release-notes-uipath-system-activities).

These pages cover packages with activities. The [OpenTelemetry exporter](opentelemetry.md) and the
[security rules](security-rules.md) of Governance add no activities. Their packages have only an
overview and a settings page. [Abstractions](extension-contracts.md), [Core](orchestrator.md) and the
[CLI](cli.md) set `GenerateStudioDocs` to `false`. They have no Studio pages, activity catalog or
designer dependencies.

## Authoring

Keep the reference factual and local to the package. Describe activity behavior and usage.
Use synthetic examples. Exclude credentials, connection strings and instructions to coding agents.

1. Write the introduction in the project's `Documentation/overview.md`. The generator adds
   the package title and links. Mention supported hosts and any unverified behavior.
2. For each public activity, add `Documentation/activities/<ClassName>.md`. Include placement,
   relevant Workflow Analyzer IDs and a minimal, self-contained activity in a fenced
   `xml` block. See [Track Event](../src/Super.AppInsights.Activities/Documentation/activities/TrackEvent.md).
   If a required input needs a variable, wrap the activity in a Sequence that declares it, as in
   [Lock Scope](../src/Super.Coordination.Activities/Documentation/activities/LockScope.md).
   The build loads and validates the first example without executing the workflow.
3. Register the activity and designer in `Resources/ActivitiesMetadata.json`.
   [PackageDocs](../tools/PackageDocs/ActivityCatalog.cs) checks the embedded metadata against
   the compiled assembly, initializes the registered view model and adds property names,
   types, required flags and defaults. Display-only widgets do not bind to activity properties.
   For input argument defaults, use literals of type `int`, `TimeSpan` or `bool`, as in
   [Retry With Backoff](../src/Super.Activities/RetryWithBackoff.cs). The generator prints
   durations in the invariant `c` format and rejects expressions that need evaluation.
   Register a generic activity such as [Poll Until](../src/Super.Activities/PollUntil.cs)
   by its CLR name, ``PollUntil`1``, with a `DefaultArgumentType`. The page file is
   `PollUntil.md`, the table shows `T` and the example uses the default type.
4. Keep public settings keys and [Studio registration](../src/Super.AppInsights.Activities/AppInsightsDesignRegistration.cs)
   in sync. [The collector](../tools/PackageDocs/SettingsCatalog.cs) supplies a settings service to
   the public design entry point. Its `settings.md` uses each editor's label, type, default,
   key and description. Only empty or public defaults belong here. The standalone package
   has no project settings.
5. Keep [telemetry-schema.md](../src/Super.AppInsights.Activities/Documentation/telemetry-schema.md)
   and [troubleshooting.md](../src/Super.AppInsights.Activities/Documentation/troubleshooting.md)
   aligned with the exporter. [The event tests](../tests/Super.AppInsights.Activities.Tests/TelemetryConventionTests.cs)
   compare both columns of the dimension table with emitted values, including optional fields.

## Verify the build

After [locked restore](../CONTRIBUTING.md#build-and-test), run the following from the repository root.
Use a fresh output directory and package version for each Studio test.

```sh
dotnet pack --no-restore -c Release -o artifacts/docs -p:MinVerVersionOverride=2.0.0-local.1
python3 -B tools/release-checks/test_docs.py
python3 -B tools/release-checks/check-docs.py artifacts/docs
```

Inspect the generated Markdown in each activity project's `obj/Release/net6.0/package-docs/`
or directly in the NuGet archive. The build tool runs on .NET 10. Neither the tool nor
its dependencies are added to the Robot's package graph. The archive check verifies that
each portable library ships a single DLL under `lib/net6.0/`. Abstractions has no dependencies
and Core depends only on Abstractions. The CLI bundles both libraries beside `Super.Cli.dll`.

## Verify Studio Desktop restore

1. Add the fresh output directory as a local feed in Studio Desktop 2026.10. In a disposable
   project with prereleases visible, install the exact builds of Activities, JSON, Extensions,
   App Insights, Audit, Calendar, Config, Coordination, Diagnostics, Guardrails, HTTP, OpenTelemetry and
   Siem. Check that Config resolves the local JSON and Extensions packages and that Extensions resolves the
   local Core and Abstractions builds.
   App Insights, Audit, Config, Coordination, Diagnostics, Governance, Guardrails, HTTP, OpenTelemetry
   and Siem. Check that Config resolves the local JSON and Extensions packages and that Extensions
   resolves the local Core and Abstractions builds.
2. Reload the project. For the thirteen packages with reference pages, compare the IDs and versions
   in `.local/docs/manifest.json` to the installed versions. Under `.local/docs/packages/<PackageId>/`,
   compare each Markdown file with its `content/docs/` counterpart in the archive. Follow the overview
   links, including each activity page, and check property defaults against the designer.
3. Record the Studio build, project compatibility, versions, page counts and result in
   [#116](https://github.com/marius-bughiu/super-activities/issues/116).

The local UiPath CLI 1.208.0 restored, analyzed and packed the Super Initialize and Track
Event examples together in Portable projects targeting .NET 6, 8 and 10. It did not create the Studio cache.
The desktop restore check remains pending.
