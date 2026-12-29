![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Cli

Check UiPath XAML entry points and test cases for Super Initialize from a terminal or CI.
The `super` .NET 10 tool runs on Windows, Linux and macOS without Studio.

## Try a preview from source

With the .NET 10 SDK, open a POSIX shell at the
[repository root](https://github.com/marius-bughiu/super-activities).
Use a fresh `artifacts/cli-tools` directory. For each rebuild, replace
`2.0.0-preview.1` throughout with a new preview version to avoid cached packages.

```sh
dotnet restore --locked-mode --configfile nuget.config -warnaserror:NU1603
dotnet pack -c Release --no-restore -o artifacts/cli-feed -p:MinVerVersionOverride=2.0.0-preview.1
dotnet tool install M.Super.Cli --version 2.0.0-preview.1 --tool-path artifacts/cli-tools --source artifacts/cli-feed
export PATH="$PWD/artifacts/cli-tools:$PATH"
```

On `dotnet tool install`, `--version` selects the **M.Super.Cli** tool. On
`super inject`, it selects the project's **M.Super.Extensions** dependency.
These versions are independent. This build puts both packages in `artifacts/cli-feed`
at `2.0.0-preview.1`. For another feed, choose an extension version it provides.
Omit `--version` on `super inject` to keep an existing version or range.

Replace `./Orders` with your UiPath project directory. Check it and preview
changes without writing files. Keep the diff out of shared logs.

```sh
super verify ./Orders --json
super inject ./Orders --version 2.0.0-preview.1 --dry-run
```

Review the diff before removing `--dry-run`. After editing, configure
the local feed and the UiPath Official feed in Studio and restore dependencies.
Run verification again and check the project with UiPath's analyzer and build tools.
Read the [CLI guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/cli.md)
for the full setup, batch operations, exit codes, settings and supported entry points.

If the tool version you want is published on NuGet.org, you can install
`M.Super.Cli` from there with `--version` set to that exact release.

## Other commands

Convert Workflow Analyzer results with
`super sarif ./Orders --input analysis.json --repository . --output orders.sarif`.
See the [SARIF guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/sarif.md)
for the tested UiPath CLI version, source mapping and CI examples.

Use the .NET 10 SDK and `super sbom ./Orders --configfile ./nuget.config` to
inventory the project's dependencies and embedded DLLs. The default output is
CycloneDX 1.6 JSON. See the [inventory guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/project-sbom.md)
for offline feeds, fixed timestamps, SPDX 2.3 and signature checks.

Check those packages for known vulnerabilities, licenses, signatures and risky feeds with
`super deps audit ./Orders --configfile ./nuget.config`. It exits 1 for a finding and 3 if a check could not run.
Public databases hold few advisories for UiPath packages, so read the
[audit guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/dependency-audit.md) before you rely on a clean result.

Studio copies the documentation of packages into the project, where coding agents read it. Check it and the skills of the project with
`super deps agent-docs ./Orders`, and an update with `super deps agent-docs --diff <package ID> <old version> <new version>`. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/agent-docs.md) explains each finding and the limits.

Use `super guard --agent claude-code` as a hook that checks the `uip` commands of a coding agent and
records each decision. The [guard guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/agent-guard.md)
has the default policy, templates for five agents and the limits. A hook is a guardrail and no security boundary.
Check a signed audit trail with `super audit verify ./trail --key key.pem`. See the
[audit trail guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-trail.md).
Use `super access usage-report ./events --grants grants.json --output ./report` to see which systems each
process used and which access of a robot account no security event used. See the
[access report guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/access-report.md)
for exports of Microsoft Sentinel and Splunk, the grants of Orchestrator and the limits of such a report.

Run `super provenance check origin/main HEAD` in CI to require a review of each file that a coding agent wrote or changed. It exits with 1 if
`.super/provenance.json` has no review of exactly the committed content, and with 2 for a shallow clone. Trailers and reviews are declared and
prove nothing. The [specification](https://github.com/marius-bughiu/super-activities/blob/main/docs/provenance.md) has the rules, and the
[guardrail kit](https://github.com/marius-bughiu/super-activities/blob/main/samples/agent-guardrails/README.md) a hook and pipelines to copy.

Compare two versions with `super diff main HEAD`. It leaves out moved boxes and other layout changes and exits with 1 for a
change and 3 if it found none but could not compare a file. Add `--commits` for a checkout of somebody else's branch. `super digest ./Orders` prints a short outline of all workflows. Both hide values
that look like a secret and read Git commits without a checkout. See the
[comparison guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/diff.md) and the
[outline guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/digest.md).

Set one policy for all robots. `super policy lint` checks it, `super policy sign` signs it and `super policy test`
shows what it makes of a project's settings. See the [policy guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md).

See why a job failed with `super trace failure --job-key <GUID>`. It names the exception, workflow file and IdRef from Application Insights,
Log Analytics, Tempo, Jaeger or a folder of failure snapshots. `super mcp --tools trace` offers this to coding agents through a read-only MCP server.
The [trace guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-command.md) has the setup and the limits.

List all processes of an estate with `super scan ./automations --json estate.json --csv estate.csv`. It reads folders, a list of
Git repositories, packages or a feed, and reports the compatibility, .NET, Minimum Robot version, packages, Super Initialize, hosts and
hardcoded secrets without their values. The report is confidential. The
[scan guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/scan.md) has queries for common questions.

Use `super jobs --help` to list jobs in one Orchestrator folder. Check the
[deployment and credential requirements](https://github.com/marius-bughiu/super-activities/blob/main/docs/cli.md#list-orchestrator-jobs)
before making a request. The tool bundles M.Super.Extensions.Core and M.Super.Extensions.Abstractions.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Cli.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
