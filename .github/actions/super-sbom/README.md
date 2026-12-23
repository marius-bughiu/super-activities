# Super SBOM for GitHub Actions and Azure Pipelines

Both runners invoke [`super sbom`](../../../docs/project-sbom.md) and write a JSON file.
They leave artifact upload to the calling pipeline. The same Node 24 script
serves both platforms and needs no npm install.

## Install the CLI

Use the .NET 10 SDK. Install the exact `M.Super.Cli` version from a trusted feed
into a fresh, private directory outside the checkout. For example, in a Bash
setup step with `TOOL_DIRECTORY`, `TOOL_CONFIG` and `CLI_VERSION` set by the pipeline,
run

```bash
NUGET_PACKAGES="$TOOL_DIRECTORY-packages" dotnet tool install M.Super.Cli \
  --version "$CLI_VERSION" --configfile "$TOOL_CONFIG" --tool-path "$TOOL_DIRECTORY"
```

The [source build instructions](../../../docs/cli.md#try-one-project) produce a
local tool feed for unreleased versions. For disconnected jobs, provision the
SDK and tool in advance. Keep tool installation independent of the scanned
project's feeds and tool manifests.

## GitHub Actions

After checkout and installation into `${{ runner.temp }}/super-tools`, use the
following step. Replace the placeholder with a reviewed full commit SHA.

```yaml
- uses: marius-bughiu/super-activities/.github/actions/super-sbom@<commit-sha>
  with:
    toolDirectory: ${{ runner.temp }}/super-tools
    target: Orders/project.json
    offline: local-feed
    output: orders.cdx.json
    timestamp: '2026-01-02T03:04:05Z'
```

## Azure Pipelines

Use an agent with the [Node 24 handler](https://learn.microsoft.com/en-us/azure/devops/extend/develop/add-build-task)
(version 4.265.1 or later). An administrator can [upload the task](https://learn.microsoft.com/en-us/azure/devops/extend/develop/upload-tasks)
from a reviewed checkout with `tfx build tasks upload --task-path .github/actions/super-sbom`.
Agents cache tasks by version. Bump the task version before uploading changes.

```yaml
- task: SuperSbom@1
  inputs:
    toolDirectory: $(Agent.TempDirectory)/super-tools
    target: Orders.nupkg
    configFile: $(Agent.TempDirectory)/trusted.config
    output: orders.spdx.json
    format: spdx-2.3
```

## Inputs and credentials

`toolDirectory` must be an absolute path containing `super` or `super.exe`.
`target` accepts a folder, `project.json` or a `.nupkg`. Supply a new `output`
file in a writable directory. Relative paths resolve from the step's working
directory. These three inputs are required.

| Optional input | Meaning |
| --- | --- |
| `format` | `cyclonedx-1.6` (default), `cyclonedx-1.7` or `spdx-2.3`. |
| `timestamp` | Fixed UTC timestamp in `YYYY-MM-DDTHH:mm:ssZ` format for reproducible output. |
| `configFile` | Trusted NuGet configuration file for resolving project dependencies. |
| `offline` | Local package feed folder. Omit `configFile` in this mode. |
| `cache` | Package cache. Omit for a fresh cache. Offline requires an empty cache. |
| `rid` | Runtime identifier such as `win-x64`. |
| `verifySignatures` | Defaults to `false`. With `true`, a failed signature check fails the step and leaves the report for inspection. |

For private feeds, grant read access only to trusted jobs. Map a CI secret to
[`NuGetPackageSourceCredentials_Orders`](https://learn.microsoft.com/en-us/nuget/consume-packages/consuming-packages-authenticated-feeds#credentials-in-environment-variables)
in the step's environment for a source named `Orders`, preserving case.
Keep credentials out of inputs, URLs and version control. The runner suppresses
child logs and propagates CLI failures. For more detail, reproduce the
command in a trusted terminal.
