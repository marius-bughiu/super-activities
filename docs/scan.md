# Scan an estate

`super scan` lists the processes in folders, Git repositories, packages or a feed. For each process it reports the compatibility,
.NET, Minimum Robot version, packages, Super coverage, hosts, hardcoded secrets and analyzer results.

The command is part of the unreleased [Super CLI](cli.md). It runs on Windows, Linux and macOS without Studio.
It reads files as text. It never restores, builds or runs a project, and writes only the reports that you name.

> **The report is confidential.** It has no secret values, but it says where they are, which systems your processes use
> and which versions are old. On Linux and macOS only you can read the new files. On Windows the folder decides, so
> choose a private one. Do not upload the report as a public build artifact.

## Run it

```sh
super scan ./automations --json estate.json --csv estate.csv --sarif estate.sarif
super scan --repos ./repositories.txt --json estate.json
super scan ./published/Orders.1.0.0.nupkg --json orders.json
super scan --feed ./published --csv estate.csv
super scan --feed estate --configfile ./nuget.config --csv estate.csv
```

A summary goes to standard output. The options write new files and never replace one.

| Input | What is scanned |
| --- | --- |
| Folders | Each `project.json` of UiPath Studio, also of libraries, test projects and projects inside other projects. The files are read as they are. A `project.json` of another tool is counted in `otherProjects`, and its folder belongs to the project above it. |
| `.nupkg` files | The project in each package. |
| `--repos <list>` | One local Git root, or https or ssh address, per line. Lines with `#` are comments. The scan reads the current commit, not your uncommitted changes. |
| `--feed <folder>` | All `.nupkg` files in the folder and below it. |
| `--feed <name>` | A source of the NuGet configuration. The scan lists the feed and reads the newest version of each package. |

A remote repository is cloned into a private temporary folder without its history and without a checkout, and deleted after the scan.
Git asks its own credential helper for a password. An address with a password or token is refused, and the
report names only its line in the list. If the temporary folder cannot be deleted, the command names it and the report is incomplete.
Git LFS files and submodules are not fetched. A feed uses the [credentials of NuGet](dependency-audit.md#audit-a-feed).

| Exit code | Meaning |
| --- | --- |
| 0 | Everything was read, and there is no finding or only analyzer findings below error. |
| 1 | At least one hardcoded secret or analyzer finding of the level error. This wins over 3. |
| 2 | The scan could not run, or it was cancelled. |
| 3 | Nothing for exit code 1, but something could not be read. |

A broken project, package or repository costs only its own row. The report names it under `problems`, and `complete` is `false`.

## Where the facts come from

A fact in the JSON report has a `state`.

| State | Meaning | CSV |
| --- | --- | --- |
| `known` | The value is in `value`. | the value |
| `unknown` | The input does not say it, says something the scan does not know, or has a file for it that cannot be read. `raw` has the text of the input. | `(unknown)` or `(unknown: raw)` |
| `absent` | It is not set or does not apply. | `(absent)` |
| `unavailable` | This kind of input cannot show it, such as the workflows of a compiled package. | `(unavailable)` |

| Fact | Source |
| --- | --- |
| Compatibility | [`targetFramework`](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-the-projectjson-file) in `project.json`: `Legacy`, `Windows` or `Portable`. A project without it is Windows - Legacy if its Studio is older than 2021.10, because [all projects were](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-the-windows-legacy-compatibility) at that time. |
| .NET | A package shows it in `lib` or in its dependency group. A project shows it in `dotNetVersion`. UiPath does not describe that property, and older projects do not have it. Then the value is `unknown`. Windows - Legacy is .NET Framework 4.6.1. |
| Minimum Robot version | The [table of UiPath](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-automation-projects): .NET 6 needs Robot 22.4, .NET 8 needs 24.10 and .NET 10 needs 26.10. Windows - Legacy has no such setting, so it is `absent`. |
| Dependencies | `project.json`, or the list in the package. An exact version such as `[24.10.3]` is written as `24.10.3`. |
| Super Initialize | The rule of [`super verify`](cli.md) for each entry point. A coded entry point is `coded`. It makes the whole fact `unknown`, and so does an entry point that cannot be read or is behind a link. Test cases count as entry points, except in a package that does not have them. A library has no entry points. |
| Super settings | The keys that start with `Super.` in `.settings`. `absent` means that nothing is saved, so all settings have their defaults. `unknown` means that a part of `.settings` cannot be read or is a link. |
| Hosts | Literal addresses, server names such as `MAIL01` in a property such as **Server**, and connection strings in workflows, coded workflows and configuration files. |
| Secrets | The checks of [SUPER-SEC-001](security-rules.md#super-sec-001) for workflows and `.cs` files, and of [SUPER-SEC-002](security-rules.md#super-sec-002) for `project.json`, configuration files and workbooks. |

`runtimeOptions.robotVersion`, which Studio writes since 2024.10, has no documented meaning. The report shows it only as `raw`.
Which Studio versions write `dotNetVersion` is [not verified](robot-compatibility.md#verify-the-estate-scan).

A project without Super Initialize can still run with Super Extensions, because a workflow that receives a trace context
[attaches by itself](workflow-attachment.md).

**A host** has only its scheme, name and port. User names, paths and queries are left out. The count is the number of places in the
project. In a list of addresses, each one with a scheme counts. A database or message broker address such as `mongodb://a:27017,b:27017`
gives every server. `(hidden)` stands for a host that looks like a secret, or for an address with a port and a later `@`, because
the text in front could be a user name and password. An address that is built at run time or read from an asset is not in the report,
and neither are file shares.

**A secret** has a rule, a file, a place and a kind. The place is a line, the name of a value, or the sheet and cell of a workbook. The value
is never in a report, a message or an error. A file name that looks like a secret is hidden too. The scan also reads disabled
activities and comments.

**A Super setting** is hidden if its name or value could be private. The scan shows numbers, names and lists, and only the host of an address.

## Packages

| Package | `sources` | What the scan can read |
| --- | --- | --- |
| Windows - Legacy | `included` | Everything. The [package holds the source files](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-publishing-automation-projects). |
| Windows and cross-platform with **Include Sources** | `included` | Everything that Studio put into the package. |
| Windows and cross-platform | `none` | `project.json`, dependencies, .NET and configuration files. Fields that need a workflow are `unavailable`. |

A package has `sources` if it is a Windows - Legacy package or has a workflow next to `project.json`. An entry point without its file
is then `missing` and named under `problems`. A test case without its file is `unavailable`, because Studio
[does not publish test cases](https://docs.uipath.com/studio/standalone/2026.10/user-guide/about-publishing-automation-projects).

A package without a project, such as a library or an activity package, is counted in `otherPackages`.

## Analyzer results

`--analysis <folder>` adds saved results of `uip rpa analyze --output json`. Name each file after the ID of its process
in the JSON report, as in `reports/automations/Orders.json` for `automations/Orders`. A report or a folder that cannot be read is named under
`problems`, and the result of its process is `unknown`.

```sh
uip rpa analyze ./automations/Orders --log-level info --output json > reports/automations/Orders.json
super scan ./automations --analysis ./reports --json estate.json
```

`--uip <path>` runs the program for each project instead. **This is no longer a pure read of text.** The UiPath CLI restores the packages
of the project and runs their analyzer rules, so use it only for projects that you trust. It gets a private copy, which is
deleted later. It does not run for packages.

The output of the UiPath CLI names neither its version nor the policy. The version is known only with `--uip`, and the policy is
`unknown`. The tests use a recorded report and a stand-in for the program. No run with the real one is
[recorded yet](robot-compatibility.md#verify-the-estate-scan).

## Questions

The queries use [jq](https://jqlang.org/) and `estate.json`. In Excel, load the CSV with **Data > From Text/CSV** and set all columns to
**Text**. Otherwise it changes the Robot version `24.10` to `24.1`. Then use the filter of the column.

**Which processes are still Windows - Legacy?** Column `compatibility`, value `windows-legacy`.

```sh
jq -r '.processes[] | select(.compatibility.value == "windows-legacy") | .id' estate.json
```

**Which processes run on Robots older than 24.10?** Column `minimumRobotVersion`. Windows - Legacy has no Minimum Robot version, so ask
for it separately.

```sh
jq -r '.processes[] | select(.minimumRobotVersion.state == "known")
  | select((.minimumRobotVersion.value | split(".") | map(tonumber)) < [24, 10]) | "\(.id) \(.minimumRobotVersion.value)"' estate.json
```

**For which processes can the scan not tell the Robot version?** Column `minimumRobotVersion`, values that start with `(unknown`.

```sh
jq -r '.processes[] | select(.minimumRobotVersion.state == "unknown") | "\(.id) \(.minimumRobotVersion.raw // "")"' estate.json
```

**Which processes do not start with Super Initialize?** Column `superInitializeFirst`, value `false`. Look at the other states too:
`(unknown: coded)` needs a person, and `(unavailable)` needs the source.

```sh
jq -r '.processes[] | select(.superInitializeFirst.value == false) | .id' estate.json
```

**Which processes use one version of a package?** Column `dependencies`, contains `UiPath.Excel.Activities 2.24.4`.

```sh
jq -r '.processes[] | select(any(.dependencies.value[]?; .id == "UiPath.Excel.Activities" and .version == "2.24.4")) | .id' estate.json
```

**Which hosts does each process use?** Columns `workflowHosts` and `configurationHosts`.

```sh
jq -r '.processes[] | .id as $id | [.hosts[].value[]?.host] | unique[] | "\($id) \(.)"' estate.json
```

**Which processes have a hardcoded secret?** Columns `workflowSecrets` and `configurationSecrets`, a number other than `0`.

```sh
jq -r '.processes[] | .id as $id | .secrets[].value[]? | "\($id) \(.rule) \(.file) \(.location) \(.kind)"' estate.json
```

## Output files

**JSON** follows [this schema](scan.schema.json). A new optional property does not change `schemaVersion`, so ignore names that you do
not know. **CSV** has one row per process. New columns are added at the end. A cell that a spreadsheet could read as a formula starts
with an apostrophe. A cell ends after 32,000 characters, and the JSON has the rest. **SARIF** has the secret findings and the analyzer
findings, for [tools that read SARIF](sarif.md).

Two scans of the same input give the same bytes. The reports have no time and no absolute path. An ID starts with the name of the
input, so scan the same folder names to compare two reports. If two IDs look the same, because a secret in the name is hidden, the later
one ends with a number such as `-2`. Windows has no file names with a colon, so there `--analysis` finds no report for a hidden name.

## Limits

- One scan reads up to 10,000 processes and 5000 packages, libraries included. A feed server can refuse to list that many. One
  process has up to 20,000 files and 256 MiB of them are read.
- A workflow has the limits of [`super diff`](diff.md). A configuration file or workbook is read up to 2 MiB, and a `.cs` file up to 250,000 characters.
  The check for secrets reads up to 250,000 characters of one value. The report names each file with a longer one.
- A list has up to 1000 hosts or secret findings of one kind.
- `.local`, `.git`, `.nuget`, `node_modules`, `bin`, `obj` and similar folders are skipped. Links are not followed. A project whose
  `project.json` is a link has a row that says so.
- The scan finds what is written in the project. It does not prove that a process uses a host, or that a process without a finding has
  no secret. It says nothing about the Robots that run the process.

Everything above a limit is named under `problems`.
