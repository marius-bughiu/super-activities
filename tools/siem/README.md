# Check UiPath activity identities

[packages.json](packages.json) pairs public CLR type names with expected security
events. Each row pins a NuGet package, its SHA-256 digest and one assembly path.
Every type in the default map has a pin. Where UiPath ships both, a package has
one version from the 2024.10 period and a current one.
Classic and modern UI Automation share a package but use different assemblies.
A `null` expectation means the default classifier should ignore that type. For
example, a generic Integration Service connector alone cannot identify AI or MCP.
The [run summary](../../docs/run-summary.md) finds Set Transaction Status and Retry
Scope by name, so they have a pin here too.

[PinnedActivityTests](../../tests/Super.Siem.Activities.Tests/PinnedActivityTests.cs)
checks the default map against these expectations offline. The
[canary](../../.github/workflows/canary.yml) checks the other half of the contract.
It reads the pinned archives from the [UiPath official feed](https://pkgs.uipath.com/official/index.json),
verifies each digest and package identity, then checks the assembly name and
public type definitions with `PEReader`. It never loads an assembly or invokes
an activity. The downloads live in a temporary directory. The job `activity-metadata` runs
every Monday, on demand and on pull requests that change this folder or the default map.
A failure on Monday opens the same tracking issue as the other canary jobs.

Run the canary check from the repository root with Python 3, curl and the .NET 10 SDK.

```sh
python3 -B tools/siem/check.py
```

For an offline check, supply a NuGet global packages directory or a directory of
original archives named `<lowercase-id>.<version>.nupkg`. A missing archive fails
the check without fetching a replacement.

```sh
python3 -B tools/siem/check.py --packages ~/.nuget/packages
```

When updating a pin, verify the runtime package and assembly path first.
Use the public type name, including generic arity. Studio labels can change
across releases and languages. Run both checks after editing the fixture.
