# UiPath Workflow Analyzer to SARIF

The composite action runs `uip rpa analyze` for one project, converts its
findings with [`super sarif`](../../../docs/sarif.md) and uploads one SARIF file
to GitHub code scanning. Set `upload: 'false'` to keep the report on the runner.
The [Azure Pipelines sample](azure-pipelines.yml) publishes a build artifact.

## Prerequisites

Use `ubuntu-latest` for a Portable project and `windows-latest` for a Windows
project. Install Node 24, the .NET 10 SDK and the project's .NET runtime.
Put these tools on a trusted `PATH` before invoking the action.

- Pin `@uipath/cli` and `@uipath/rpa-tool` to `1.208.0` together. Use
  `npm ci --ignore-scripts --no-fund --no-audit` with a reviewed lockfile and
  add the resulting `node_modules/.bin` to `PATH`. This repository uses the
  [robot checks lockfile](../../../tools/robot-checks/package-lock.json).
  The action disables version sync and checks the CLI version.
- Install an exact `M.Super.Cli` version that includes `super sarif`. For
  unreleased commands, follow the [local tool instructions](../../../docs/cli.md#try-one-project).

Analysis can load project dependencies. Use trusted code, feeds and rules in
jobs with upload permissions or credentials. For fork tests use an isolated
runner, read-only permissions, no secrets and `upload: 'false'`.

## GitHub Actions

Add these permissions to the upload job and the action after checkout and tool
setup. Replace the placeholder with a reviewed commit SHA. Private repositories
need GitHub Code Security enabled.

```yaml
permissions:
  contents: read
  actions: read
  security-events: write
```

```yaml
- uses: marius-bughiu/super-activities/.github/actions/super-sarif@<commit-sha>
  id: orders
  with:
    project: Processes/Orders
    category: super/Orders
    configFile: nuget.config
```

`project` must be a directory containing `project.json` inside the checkout.
Relative input paths resolve from the checkout root.
Keep `category` stable across reruns and distinct across projects. Upload once
per project and commit. Avoid categories that differ only by punctuation or
case. GitHub [matches results by tool and category](https://docs.github.com/en/code-security/how-tos/find-and-fix-code-vulnerabilities/integrate-with-existing-tools/upload-sarif-file).

| Optional input | Meaning |
| --- | --- |
| `configFile` | NuGet configuration for the analyzer. Excludes user and machine sources. A local feed can supply dependencies, but first-time tool downloads and tenant checks may need network access. |
| `governanceFile` | Requested policy file, such as a Studio RuleConfig.json. |
| `governanceFileType` | Reader for that file. Use `AutomationOps` (default) or `Studio` for a Studio RuleConfig.json. See the [policy check](../../../docs/sarif.md#which-policy-ran) before using `Default`. |
| `policy` | Independently confirmed effective policy label. Defaults to `unknown`. Use 1–128 ASCII letters, digits or `._:-` characters without a leading dash. |
| `upload` | `true` (default) uploads to GitHub. `false` only produces the SARIF file. |

[UiPath checks the signed-in tenant first](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-rpa-analyze).
A published Automation Ops policy overrides the requested file. The CLI can
fall back to the requested file or compiler defaults. Leave `policy` as
`unknown` unless the effective policy is known.

The action includes informational findings and lets error-level findings reach
the report. A failed analysis or conversion stops the job before upload. The
action suppresses raw analyzer logs and removes the intermediate JSON. Read
`${{ steps.orders.outputs.sarif }}` for the report's absolute path on this runner.

## Azure Pipelines

Copy the [sample steps](azure-pipelines.yml) into a Linux job with the pinned
tools above. Change `Orders` to your Portable project's folder and use a distinct
filename for each project. Collect all reports in one
[`CodeAnalysisLogs` build artifact](https://learn.microsoft.com/en-us/azure/defender-for-cloud/azure-devops-extension).
Configure any downstream ingestion separately.
