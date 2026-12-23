# M.Super.Cli

## Initial release

- `super verify` and `super inject` recognize an initial Load Configuration
  and keep it immediately before Super Initialize.

- Convert UiPath Workflow Analyzer JSON to SARIF 2.1.0 with `super sarif`.
- Generate a CycloneDX or SPDX inventory of a UiPath project or process package with `super sbom`.
- List jobs in one Orchestrator folder with `super jobs`. Supply credentials through the process environment.
- Check XAML entry points and test cases with `super verify`. Use `--json` for source locations.
- Preview a change with `super inject --dry-run` and apply it locally to a project, tree or repository list.
