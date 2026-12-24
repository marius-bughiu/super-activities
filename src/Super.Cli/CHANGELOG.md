# M.Super.Cli

## Initial release

- `super verify` and `super inject` recognize an initial Load Configuration
  and keep it immediately before Super Initialize.

- Check the `uip` commands of coding agents with `super guard`, a hook for Claude Code, Codex, Copilot CLI,
  Gemini CLI and Antigravity. A policy allows, asks or denies each command. Unknown commands are denied. Each
  decision writes one audit record without secrets. No agent has run it live yet.
- Convert UiPath Workflow Analyzer JSON to SARIF 2.1.0 with `super sarif`.
- Generate a CycloneDX or SPDX inventory of a UiPath project or process package with `super sbom`.
  Only SPDX reports use SHA-1, because the format requires it. If the operating system refuses
  SHA-1, the command says so and writes no report.
- Audit the packages of a project, a process package or a feed with `super deps audit`. It checks advisories from OSV and
  nuget.org, licenses, signatures, versions, feeds and confusable IDs against a policy, lists assemblies with native calls or
  process starts, and writes a table, JSON or SARIF. `super deps snapshot` prepares an audit without a network.
- List jobs in one Orchestrator folder with `super jobs`. Supply credentials through the process environment.
- Git and the .NET SDK are started from the folders in `PATH` only, never from the current folder.
- Check XAML entry points and test cases with `super verify`. Use `--json` for source locations.
- Preview a change with `super inject --dry-run` and apply it locally to a project, tree or repository list.
