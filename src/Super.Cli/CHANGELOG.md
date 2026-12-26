# M.Super.Cli

## Initial release

- `super verify` and `super inject` recognize an initial Load Configuration
  and keep it immediately before Super Initialize. They also work for a project in OneDrive.

- Report which systems each process used and which access of a robot account no event used with `super access usage-report`.
  It reads security events of Super as JSON Lines or as results of Log Analytics and Splunk, and writes CSV and JSON.
  `super access grants` reads the folders, accounts, roles and asset names from Orchestrator.
- Check the `uip` commands of coding agents with `super guard`, a hook for Claude Code, Codex, Copilot CLI,
  Gemini CLI and Antigravity. A policy allows, asks or denies each command. Unknown commands are denied. Each
  decision writes one audit record without secrets. No agent has run it live yet.
- Require a recorded review of each file that a coding agent wrote or changed with `super provenance check`. It reads trailers and
  `.super/provenance.json` from Git and compares the SHA-256 of the committed content. A shallow clone fails.
- Compare workflows, `project.json` and the Object Repository with `super diff`. Versions are files, folders or Git commits.
  Layout changes are left out, and moved activities are recognized. The report is text, Markdown or JSON with a schema.
  `.github/actions/super-diff` keeps one comment on a pull request up to date.
- Print a compact outline of a workflow or a project with `super digest`. It has a size limit and names what it left out.
- Check the hash chains, signatures and timestamps of an audit trail with `super audit verify`. It names
  the first bad record and with a job list each job without a chain. It also compares each
  [attached evidence file](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-evidence.md#verify-the-evidence) with its record, unless you add `--skip-evidence`.
- List the processes of an estate with `super scan`. It reads folders, Git repositories, packages or a feed and reports the
  compatibility, .NET, Minimum Robot version, packages, Super Initialize, Super settings, hosts, hardcoded secrets and analyzer results.
  The report is CSV, JSON with a schema and SARIF. No scanned file is changed or executed.
- Convert UiPath Workflow Analyzer JSON to SARIF 2.1.0 with `super sarif`.
- Generate a CycloneDX or SPDX inventory of a UiPath project or process package with `super sbom`.
  Without `--configfile` it uses the NuGet settings of the user and the machine. It ignores settings
  in the project and in the temporary folder.
  Only SPDX reports use SHA-1, because the format requires it. If the operating system refuses
  SHA-1, the command says so and writes no report.
- Sign, check and test one [policy for all robots](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md) with
  `super policy sign`, `lint` and `test`. The key can stay in a hardware module or a key service.
- Audit the packages of a project, a process package or a feed with `super deps audit`. It checks advisories from OSV and
  nuget.org, licenses, signatures, versions, feeds and confusable IDs against a policy, lists assemblies with native calls or
  process starts, and writes a table, JSON or SARIF. Without `--configfile` it uses the same NuGet settings as `super sbom`, and it
  reports missing signatures also if these settings require them. `super deps snapshot` prepares an audit without a network.
- Show the activities, faults and slowest steps of a job with `super trace`. It reads Application Insights and Log Analytics with
  Microsoft Entra ID, Tempo, Jaeger or a folder of failure snapshots, and names the workflow file and IdRef of a fault with how
  certain they are. API keys are not accepted.
- Offer the same views to coding agents with `super mcp`, a read-only MCP server. No tool group is on by default.
- List and check what packages and skills tell coding agents with `super deps agent-docs`. It finds text aimed at an agent, hidden
  characters, encoded text, links, scripts and tools that need no question. `--diff` compares two versions of a package.
- List jobs in one Orchestrator folder with `super jobs`. Supply credentials through the process environment.
- Git and the .NET SDK are started from the folders in `PATH` only, never from the current folder.
- Check XAML entry points and test cases with `super verify`. Use `--json` for source locations.
- Preview a change with `super inject --dry-run` and apply it locally to a project, tree or repository list.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Cli.md)
  that lists the connections, data, local files, secrets and permissions of this package.
