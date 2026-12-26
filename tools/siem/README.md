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

## Check the Azure template

[bicep.py](bicep.py) compiles and lints the [template for Microsoft Sentinel](../../src/Super.Siem.Activities/tools/sentinel/main.bicep)
and the one of the [detection rules](../../detections/sentinel/rules.bicep)
and compares the results with the columns and queries beside them. A warning fails the check, because Bicep reports a
wrong property name only as a warning. The script needs the [Bicep CLI](https://learn.microsoft.com/en-us/azure/azure-resource-manager/bicep/install)
on the path. CI uses the one in GitHub's Ubuntu image and deploys nothing.

```sh
python3 -B tools/siem/bicep.py
```

To add a field to the security record, change the [schema](../../docs/telemetry/security), then add a row to
[columns.json](../../src/Super.Siem.Activities/tools/sentinel/columns.json) and to the table in the [guide](../../docs/sentinel.md#columns).
[SentinelTemplateTests](../../tests/Super.Siem.Activities.Tests/SentinelTemplateTests.cs) fails until all of them match.

## Check the detection rules

[test_detections.py](test_detections.py) checks the [detection rules](../../detections/README.md). [sigma.py](sigma.py) runs each Sigma rule against
its samples. It knows only the part of Sigma that the rules use and fails on anything else. The KQL and SPL queries are read
and not run. Their events, columns and field names must exist, and a counting query must have the groups and the limit of its Sigma rule. For five
queries the tests repeat the logic in Python to check their samples.

```sh
python3 -B -m unittest discover tools/siem
```
