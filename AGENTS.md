# Working on Super Activities

## Build and test

Use the [.NET 10 SDK](global.json) and the .NET 8 runtime. From the repository root, leave
`NUGET_PACKAGES` unset so [NuGet](nuget.config) uses the local cache and source mappings.

```sh
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
```

Add a regression test for each fix. Exercise success, failure and disabled paths where applicable.
Keep the [coverage floor](tests/coverage-floor.txt) intact on [both runtimes and OSes](.github/workflows/ci.yml).
For changes to [private workflow hooks](src/Super.Extensions/LiveExecutionHook.cs), update
[contract tests](tests/Super.Extensions.Tests/WorkflowContractTests.cs) and distinguish in-process
results from [live Robot evidence](docs/robot-compatibility.md).

## Add an activity

- Follow [Write Message](src/Super.Activities/WriteMessage.cs) for a standalone activity.
  Choose distinct type and display names. Avoid UiPath activity names and the `uip` namespace.
  Use [`SUPER-` rule IDs](src/Super.Extensions/SuperInitializeAnalyzerRule.cs) for analyzers.
- Match argument names, directions and types in a [DesignPropertiesViewModel](src/Super.Activities/ViewModels/WriteMessageViewModel.cs).
  Register the activity, designer, category and icon in [ActivitiesMetadata.json](src/Super.Activities/Resources/ActivitiesMetadata.json).
  Test [execution](tests/Super.Extensions.Tests/ExtensionFrameworkTests.cs) and
  [designer activation and binding](tests/Super.AppInsights.Activities.Tests/DesignerTests.cs).

## Add an extension

- The [Extensions framework](src/Super.Extensions/SuperAttacher.cs) attaches a dispatcher per workflow.
  [Discovery](src/Super.Extensions/ExtensionDiscovery.cs) resolves direct project dependencies through
  the host. Implement [IActivityExtension](src/Super.Extensions/IActivityExtension.cs) on a public
  concrete class with a public parameterless constructor. Declare it with the assembly attribute
  shown in [AppInsights.cs](src/Super.AppInsights.Activities/AppInsights.cs). Self-hosted callers
  can [pass instances directly](src/Super.Extensions/SuperExtensions.Runtime.cs).
- Follow the [Application Insights sink](src/Super.AppInsights.Activities/AppInsightsActivityExtension.cs).
  Keep state per run. [OnBeforeExecute can follow the activity body](tests/Super.Extensions.Tests/CallbackTimingTests.cs).
  The [dispatcher](src/Super.Extensions/ExtensionDispatchTrackingParticipant.cs) isolates exceptions
  from `AppliesTo` and both callbacks. Keep callbacks bounded.
- One capture opt-in can expose [filtered live values](src/Super.Extensions/IActivityExtension.cs)
  to every applicable extension. Apply the run's [redaction rules](docs/telemetry-capture.md) before
  export. Test [discovery and concurrent runs](tests/Super.Extensions.Tests/ProjectDiscoveryTests.cs),
  [callback failures](tests/Super.Extensions.Tests/FailureIsolationTests.cs) and
  [telemetry filtering](tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs).

## Add a package

1. Follow [Super.Activities.csproj](src/Super.Activities/Super.Activities.csproj). For ID
   `M.Super.X.Activities`, use `src/Super.X.Activities/Super.X.Activities.csproj`, target `net6.0`
   and set `MinVerTagPrefix` to `M.Super.X.Activities-v`. Keep [nullable enabled](Directory.Build.props)
   and host runtime references private. Embed `Resources/ActivitiesMetadata.json` and link the
   embedded [icon](assets/super-activities.png) under `Resources/Icons`. Match its filename in `IconKey`.
   [Shared targets](Directory.Build.targets) supply MinVer and NuGet assets.
2. Add projects to [super-activities.slnx](super-activities.slnx). Update [central versions](Directory.Packages.props)
   and [feed mappings](nuget.config) as needed. [Regenerate and commit affected packages.lock.json files](CLAUDE.md#restoring-and-updating-dependencies).
3. Follow the [xUnit test project](tests/Super.AppInsights.Activities.Tests/Super.AppInsights.Activities.Tests.csproj)
   for both test targets and direct host dependencies. Include `System.Activities.Metadata` in the
   test project for designer initialization. Add new activity suites to [CI](.github/workflows/ci.yml),
   the [coverage checker](tools/coverage/check.py) and the [local example](CLAUDE.md#runtime-compatibility-and-coverage).
4. Update [release.yml](.github/workflows/release.yml) push tags, manual dispatch package options
   and the escaped `packages` pattern in `resolve`. Extend [tag tests](tools/release-checks/test-tags.sh).
   For sibling dependencies, extend both [release pinning and package verification](CLAUDE.md#cross-package-dependency-important).
   Give each new dependency project a [version override](src/Super.Extensions/Super.Extensions.csproj).
5. Update [README packages](README.md#packages), the [roadmap package map](ROADMAP.md#package-map)
   and [package and tag tables](CLAUDE.md#packages). Verify the [owner's existing NuGet trusted publishing
   policy](CLAUDE.md#one-time-setup-already-required-for-publishing) and [GitHub release controls](tools/release-checks/check-settings.sh).
   Use the [manual dry run](CLAUDE.md#workflows) to verify packaging without publishing.
