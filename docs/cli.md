# Super CLI

Use `super verify` to find XAML entry points and tests that start work before
**Super Initialize**. Use `super inject` to preview and apply the edits. Both run
offline without Studio on Windows, Linux and macOS. They read project files
without loading project assemblies, evaluating expressions or running a workflow.
Use [`super jobs`](#list-orchestrator-jobs) to query one folder in Orchestrator
over HTTPS. This command runs independently of the local project.
Use [`super sbom`](project-sbom.md) to resolve package references in a temporary
directory and inspect every embedded DLL. It needs the .NET 10 SDK. The
[GitHub Action and Azure Pipelines task](../.github/actions/super-sbom) run the
same command.
Use [`super deps audit`](dependency-audit.md) to check the packages of a project, a process package or a feed for
known vulnerabilities, licenses, signatures and risky feeds. [`super deps agent-docs`](agent-docs.md) checks what
these packages and the skills in the project tell coding agents.
Use [`super policy`](#sign-check-and-test-a-policy) to sign, check and test one policy for all robots.
Use [`super trace`](trace-command.md) to see what a job did and where it failed, from your telemetry or its failure
snapshots, and `super mcp` to offer this to a coding agent.
Use [`super sarif`](sarif.md) to turn Workflow Analyzer JSON into SARIF 2.1.0.
The [GitHub action](../.github/actions/super-sarif) can analyze one project and
upload the report to code scanning.
Use [`super scan`](scan.md) to list the processes in folders, Git repositories, packages or a feed with their
compatibility, Robot version, packages, Super coverage, hosts and hardcoded secrets.
Use [`super guard`](agent-guard.md) as a hook of Claude Code, Codex and other coding
agents. It allows, asks or denies their `uip` commands and records each decision.
Use [`super access`](access-report.md) to compare the access of robot accounts with the systems that their security
events name.
Use [`super provenance check`](provenance.md) in CI to require a recorded review of each file that a coding agent wrote or changed.

Use [`super diff`](diff.md) to compare two versions of workflows, `project.json` and the Object Repository without
layout changes. The [GitHub action](../.github/actions/super-diff/README.md) comments the result on a pull request.
Use [`super digest`](digest.md) to print a short outline of a workflow or a project for a reviewer or a coding agent.

## Try one project

`M.Super.Cli` is an unreleased .NET 10 tool. It runs outside the Robot. To try
the source version from this repository, use the .NET 10 SDK and a fresh local
tool directory. In a POSIX shell at the repository root, run

```sh
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet pack -c Release --no-restore -o artifacts/cli-feed -p:MinVerVersionOverride=2.0.0-preview.1
dotnet tool install M.Super.Cli --version 2.0.0-preview.1 --tool-path artifacts/cli-tools --source artifacts/cli-feed
export PATH="$PWD/artifacts/cli-tools:$PATH"
```

Use a new preview version for each local build so a cached package cannot stand
in for changed code. Configure the local feed and the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
in Studio before restoring the workflow. The tool and the workflow dependency
have independent versions. In these examples the local build supplies both.

```sh
super verify ./Orders
super inject ./Orders --version 2.0.0-preview.1 --dry-run
super inject ./Orders --version 2.0.0-preview.1
super verify ./Orders --json
```

Use either a project directory or its `project.json`. Review the diff before
editing. A changed line can contain existing expressions or sensitive values.
Keep previews off shared logs. The tool adds a direct, exact
`M.Super.Extensions` dependency, for example `[2.0.0-preview.1]`. Supply a
version available on your feed when the dependency is missing. To keep an
existing version or range, omit `--version`. A conflicting request stops the edit.
Use Studio or its [Project Dependencies Mass Update tool](https://docs.uipath.com/studio/standalone/latest/user-guide/project-dependencies-mass-update)
to change package versions.

Use a Windows or cross-platform (`Portable`) project. If `targetFramework` in
`project.json` is `Legacy`, `verify` reports `unsupported-target` even if Super
Initialize is already present. Convert the Windows-Legacy project to Windows
in Studio before adopting Super. `inject` stops the entire batch before showing
a preview or writing any file. Both commands skip libraries and make no
assumption about a missing `targetFramework`.

If you use `M.Super.AppInsights.Activities` 1.0.1, keep `M.Super.Extensions` at 1.0.1
or [upgrade both together](package-identity.md#upgrading-existing-projects) in Studio.
`verify` reports `incompatible-dependency` for an exact 1.0.1 and 2.x pair, including
2.x previews. `inject` refuses that pair before previewing or writing any file.

**After editing**, restore dependencies and review [Project Settings → Super Extensions](https://docs.uipath.com/studio/standalone/2026.10/user-guide/configuring-activity-project-settings)
in Studio. Accept the defaults or configure the allowed extensions and capture
policy there. Studio owns the undocumented `.settings` files. The tool reports
this step and leaves that directory untouched. It adds no credentials, exporter
or telemetry destination. Check which direct dependencies declare extensions
before running the project. See [configuration](configuration.md).

## What changes

The CLI reads `main`, `entryPoints[].filePath` and the non-template test cases
in `designOptions.fileInfoCollection` with a `testCaseId`. Duplicate paths are
processed once. Libraries are skipped. Coded entries get a SUPER-007 reminder
to add the [coded workflow adapter](coded-workflows.md).
Child workflows are outside the edit unless listed separately.

| Root | Placement |
| --- | --- |
| Sequence | Before the first activity, after declarations. |
| Flowchart | A new start step runs the initializer and connects to the old start node. Existing back edges retain their targets. |
| State Machine | First in the initial state's Entry. A single existing action gets a Sequence wrapper. Other states are unchanged. |

The analyzer and CLI share the [first-activity rule](../src/Shared/Placement.cs).
One [Load Configuration](configuration-activities.md) may run immediately
before Super Initialize in the entry Sequence, including a Sequence in the
start step or initial state's Entry. In this case injection adds Super Initialize
after the loader in that Sequence and preserves the graph. For repeated,
shared or nested loads that cannot be edited safely, arrange the pair manually.

The CLI follows named activity references, including a FlowStep's Action
attribute. A null action lets the next step run first. A missing or ambiguous
action target stops the check so the tool cannot skip executable work.
For standard workflow statements, both the workflow XML namespace and
`clr-namespace:System.Activities.Statements;assembly=System.Activities` are supported.
A disabled initializer, one in a later branch or a similarly named activity
from another assembly cannot satisfy the rule. A correctly initialized workflow
stays byte-for-byte unchanged. An existing later initializer with settings
requires a manual move to preserve its configuration. An unconfigured one is
left in place. In a [Robotic Enterprise Framework](https://github.com/UiPath/ReFrameWork)
process, returning to Init can repeat initialization. Use a framework version
with [idempotent attachment](workflow-attachment.md).

Only the inserted elements and required graph connections change. The tool
reuses in-scope namespaces or adds local declarations, selects unused designer
IDs, preserves ViewState and keeps source encoding and line endings. Use UTF-8
or BOM-marked UTF-16. The 32 MiB limit applies to each original file and its proposed
edit, including the byte order mark. The CLI checks both before previewing or writing.
XAML is limited to 16 Mi characters, 100,000 elements and 512 nesting levels. Ambiguous start
nodes, unsupported roots, DTDs, links in project paths and paths outside the
project require manual review. A project can be in OneDrive. Windows downloads
a file that is only in the cloud when the tool reads it.

Dry runs show a text preview with no context lines. The preview uses terminal
line endings and marks a changed final line without a newline. To keep the
original encoding, byte order mark and line endings, apply edits with
`super inject` after reviewing the preview.

## Use verification in CI

| Exit | Meaning |
| --- | --- |
| 0 | All applicable checks passed, or injection or preview succeeded. Review skipped projects and manual steps. |
| 1 | Verification found an unsupported target, missing initialization, a missing direct dependency or incompatible package pins. |
| 2 | Invalid input, unsupported edit, unreadable file or Git failure. |

`verify --json` writes one object to stdout. Each item in `projects` includes the
project directory, dependency, settings folder presence, skip reason, manual
steps, files and findings. An error at exit 2 has an `error` message and an empty
`projects` array. Files contain `activities` in document order with the relative file,
one-based opening line, designer `idRef` (null when absent) and type. Graph nodes
with designer IDs are also included. This is a source map. It cannot infer the
runtime type of every custom XAML object. SUPER-001 points to the step where
initialization was expected, the loader if it stands alone, or the container
if there is no executable step. For example, an entry in `findings` is

```json
{
  "code": "SUPER-001",
  "file": "Tests/Checkout.xaml",
  "line": 12,
  "idRef": "WriteLine_2",
  "message": "Place Super Initialize first or immediately after Load Configuration in the entry sequence."
}
```

In a workflow repository, pin the CLI from your feed in a local tool manifest
and commit the manifest. For a repository without a manifest, run

```sh
dotnet new tool-manifest
dotnet tool install M.Super.Cli --local --version 2.0.0-preview.1
```

On a runner with checkout, the .NET 10 SDK and that feed configured, add

```yaml
- name: Verify UiPath initialization
  shell: bash
  run: |
    dotnet tool restore
    dotnet tool run super verify --tree ./Processes --json > super-verify.json
```

To check the staged files locally, restore the tool once and add the following
to a POSIX pre-commit hook. Set the executable bit and adjust `Processes` to
match your repository.

```sh
#!/bin/sh
set -eu
snapshot=$(mktemp -d)
trap 'rm -rf "$snapshot"' EXIT
git checkout-index --all --prefix="$snapshot/"
dotnet tool run super verify --tree "$snapshot/Processes"
```

## Roll out in batches

```sh
super verify --tree ./Processes
super inject --tree ./Processes --version 2.0.0-preview.1 --dry-run
super inject --repos ./repos.txt --version 2.0.0-preview.1 --dry-run
super inject --repos ./repos.txt --version 2.0.0-preview.1 --branch codex/add-initializer
super verify --repos ./repos.txt --json
```

When you select one project, `verify` and `inject` also check for a nested
`project.json` in each folder on the path to a XAML entry or test. Suppose
you select a Windows project that lists `Child/Main.xaml`. If `Child/project.json`
targets Windows-Legacy and lists `Main.xaml`, `verify` reports `unsupported-target`
on `Child/project.json` and `inject` stops before preview or write. You can still
edit the parent's entry if the child lists only `Other.xaml` or is a library.

When checking a nested owner, the CLI compares names without regard to case,
including spellings such as `Straße.xaml` and `Strasse.xaml`. It also matches
`Café.xaml` whether the accent is part of the letter or a separate character.
If the directory lists both spellings as separate entries, the CLI treats
them as distinct. It keeps the original path for file access.

Neither command searches above the selected project or in unrelated folders
for other projects that share the workflow. Use `--tree` on the common folder
to check all the projects together. Any selected Windows-Legacy process
blocks injection for the whole batch.

Tree mode searches recursively and edits files in place, including nested
projects. When two supported projects name the same workflow, both reports include it
and injection edits the file once. Conflicting edits or ambiguous differences
in path casing stop planning before any file is written. The search skips linked directories,
`.git`, `.local`, `.settings`, `.nuget`,
`node_modules`, `bin` and `obj`. It performs no Git operations.

Repository mode reads one trusted local Git worktree root per line. Relative
paths start at the list file's directory. Blank lines and lines beginning with
`#` are ignored. List nested repositories separately. For example

```text
# repos.txt
./Orders
./Returns
```

The tool plans every edit first. Select one worktree per repository for
injection. Linked worktrees share branch names. Use Git with
[`rev-parse --path-format=absolute`](https://git-scm.com/docs/git-rev-parse)
so the tool can identify the common Git directory before switching branches.
Git must be in a folder of the `PATH` environment variable. The tool never starts
a program from the current folder.
A repository with changes to apply must have a
clean worktree, tracked target files and a new branch name. Preview creates no
branch. Applying creates and checks out `codex/super-initialize` by default,
then commits only the affected paths once per changed repository. No command
pushes. Local Git hooks and signing settings apply. If a commit fails, inspect
the indicated branch and worktree. Earlier repositories can already have local
commits. If a file write fails, the tool attempts to restore every earlier
edit in that batch. A concurrent change can prevent restoration. The command
exits 2 and lists any files it could not restore. A second run over cleanly
initialized files creates no commit.

## Enforce placement in Studio and CI

Follow the [Automation Ops policy guide](governance.md) to merge the
[sample rules](RuleConfig.json) into the team's Studio rules and enforce
analysis before publishing. ST-USG-027 requires a direct M.Super.Extensions
dependency. SUPER-001 checks initialization placement. Run the same checks
after generating a project outside Studio. From the repository root with a
test project in `Orders`, try the sample separately from the normal checks.

```sh
set -e
uip rpa analyze ./Orders --policy-file-type Studio --policy-file ./docs/RuleConfig.json --stop-on-rule-violation
uip rpa build ./Orders
uip rpa analyze ./Orders --stop-on-rule-violation
```

Inspect the findings even when the analyzer command succeeds. The
[round-trip test](../tools/robot-checks/inject.py) checks for SUPER-001 errors
on the original VB and C# workflows, then builds and analyzes the edited projects
on Windows and Linux. It also checks line mappings, designer IDs, repeat runs,
test cases, skipped libraries and restored package hashes. These checks do
not run jobs on a Robot.

## Check an audit trail

`super audit verify <folder> --key <PEM file>` checks the hash chains and signatures of the
[audit trail](audit-trail.md#verify-a-trail) and names the first bad record. With `--jobs` or `--orchestrator` it also
reports jobs without a chain. It exits 0 for complete chains, 1 for a problem and 2 if the check could not run.
It also compares [attached evidence files](audit-evidence.md#verify-the-evidence) with their records. `--skip-evidence` leaves them out.

## Sign, check and test a policy

A [signed policy](signed-policy.md) sets rules for every robot. The commands work offline and send nothing.

```sh
super policy lint policy.json
super policy sign policy.json --key policy-key.pem --out policy.jws
super policy test policy.jws settings.json
```

`lint` finds unknown settings and values that a policy cannot have. With `--keys` it also checks who signed. `sign` refuses
a policy with such problems and prints the key pin for the robots. For a key in a hardware module or a key service,
[sign in two steps](signed-policy.md#sign-with-a-key-service). `test` shows what a policy makes of a project's settings.

The exit codes are those of `super deps audit`: 0 without findings, 1 with findings, 2 for invalid input or a failure
and 3 if a result is incomplete. For `test` a finding is a setting that the policy overrides. The guide lists
[what it compares](signed-policy.md#see-the-effect-on-a-project).

## List Orchestrator jobs

Run `super jobs --help` for the available selectors. Supply a trusted deployment,
one folder and one authentication method. The tool reads credentials from the
process environment. Have your secret manager supply the variables for this
command. Keep credentials out of arguments, URLs, project files and logs.

For a confidential [external application](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/configuring-access-for-external-apps),
set `SUPER_ORCHESTRATOR_CLIENT_ID` and `SUPER_ORCHESTRATOR_CLIENT_SECRET`.
Use the scope authorized for your deployment. These examples assume an
application with `OR.Default` and a role that permits viewing jobs in the folder.
Check the [standalone OAuth settings](https://docs.uipath.com/orchestrator/standalone/2026.10/api-GuidE/accessing-uipath-resources-using-external-applications)
for your installation.

```sh
super jobs --deployment cloud --organization acme --tenant operations \
  --auth external --scope OR.Default --folder-id 42

super jobs --deployment standalone --url https://orch.example.org/Orchestrator \
  --auth external --scope OR.Default --folder-path 'Shared/Orders'
```

Automation Cloud defaults to `https://cloud.uipath.com`. For another Cloud
authority, pass its HTTPS origin with `--url`. For Automation Suite, use
`--deployment suite` with `--url`, `--organization` and `--tenant`. For
standalone Orchestrator, supply the installation root including any virtual
directory. Omit `/odata`. Confirm the URL before running the command because
the selected deployment receives the credentials or token.

Where personal access tokens are supported, set `SUPER_ORCHESTRATOR_PAT`
and use `--auth pat` without `--scope`. Standalone token support depends on
the installation and remains unverified. This Cloud example uses a folder
with a non-ASCII name.

```sh
super jobs --deployment cloud --organization acme --tenant operations \
  --auth pat --folder-path-encoded 'Shared/注文' --page-size 50
```

Choose `--folder-id` for a positive numeric ID, `--folder-key` for a GUID or
`--folder-path` for an ASCII path. For non-ASCII names, pass the original
text to `--folder-path-encoded`. The client encodes it once.

The CLI accepts the [outbound HTTP profile](outbound-http.md) as JSON in
`SUPER_EXTENSIONS_OUTBOUND_HTTP`. For an authenticated proxy, supply the
password separately in `SUPER_EXTENSIONS_PROXY_PASSWORD` for this process.
The CLI cannot read workflow assets or resolve `asset:` references.

`--page-size` accepts 1 through 100 and defaults to 100. The client fetches
all pages in increasing job ID order. If the total changes or pages overlap,
rerun the command. On success the command exits 0 and prints one JSON object
with the reported total and each job's ID, key and state. Unrecognized states
appear as `Unknown`. Treat job IDs and keys as operational data.

```json
{"count":1,"jobs":[{"id":123,"key":"3ca726f0-00f2-4c3a-a6de-2f2c8a9ba577","state":"Successful"}]}
```

An invalid command, cancellation or request failure exits 2 with a diagnostic
on stderr. See the [Orchestrator guide](orchestrator.md) for deployment,
permissions and retry behavior.
