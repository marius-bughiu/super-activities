# Guardrail kit for repositories with coding agents

This folder is a small repository with a UiPath project. A hook and two pipelines run the same checks, and a change
from a coding agent needs a recorded review before it can pass.

`M.Super.Cli`, `M.Super.Extensions` and `M.Super.Governance.Activities` are not released yet. Until then, build them with
`pack.ps1`, use your versions in `.config/dotnet-tools.json` and `Orders/project.json`, and put your feed into `checks/nuget.config`.

| File | Use |
| --- | --- |
| [.githooks/pre-commit](.githooks/pre-commit) | Checks what is staged, with the staged script, rules and tool versions. Works with Git for Windows, macOS and Linux. |
| [.github/workflows/automation-checks.yml](.github/workflows/automation-checks.yml) | GitHub Actions |
| [azure-pipelines.yml](azure-pipelines.yml) | Azure Pipelines |
| [checks/check.sh](checks/check.sh) | `super verify`, `super digest` and `uip rpa analyze` for one project. The hook and both pipelines call it. |
| [checks/RuleConfig.json](checks/RuleConfig.json) | [Our policy file](../../docs/governance.md) with the main [security rules](../../docs/security-rules.md) on the level Error |
| [.super/provenance.json](.super/provenance.json) | [Reviews](../../docs/provenance.md) of files from agents. The entry is an example. |
| [AGENTS.md](AGENTS.md) | Rules for the agents |
| [.github/CODEOWNERS](.github/CODEOWNERS) | Who must approve a change. It covers every file except the workflows and the code of the project. |
| [package.json](package.json), [package-lock.json](package-lock.json), [.npmrc](.npmrc) | The pinned UiPath CLI |
| [.config/dotnet-tools.json](.config/dotnet-tools.json) | The pinned Super CLI |
| [checks/nuget.config](checks/nuget.config) | The only feed for the Super CLI. A `nuget.config` in another folder has no effect on it. |
| [.gitattributes](.gitattributes) | The same line ends in every commit |

## Set it up

1. Copy the files into your repository and replace `Orders` with the folder of your project in the hook, the workflow and the
   pipeline. For several projects, repeat the call of `check.sh` with another report folder.
2. Merge `checks/RuleConfig.json` into the full policy file of your team. The file alone can turn off other rules. See
   [Configure a Studio policy](../../docs/governance.md#configure-a-studio-policy-in-automation-ops).
3. Read the licence of the UiPath CLI. The pipelines install it with `npm ci`, and the kit accepts nothing for you.
4. Put your registry proxy into `.npmrc`, your NuGet feed into `checks/nuget.config` and your team into `.github/CODEOWNERS`. Empty the
   list in `.super/provenance.json`.
5. Add the files with `git add`, make the script executable in Git and turn on the hook. Each clone needs the last three commands.

   ```sh
   git update-index --chmod=+x .githooks/pre-commit
   dotnet tool restore --configfile checks/nuget.config
   npm ci
   git config core.hooksPath .githooks
   ```

6. Make both jobs required. On GitHub use a branch rule that also requires a review from Code Owners. Azure Repos ignores `pr:` in the
   YAML file, so add a [build validation policy](https://learn.microsoft.com/en-us/azure/devops/repos/git/branch-policies#build-validation). It does not
   read `CODEOWNERS` either. [Include the team automatically](https://learn.microsoft.com/en-us/azure/devops/repos/git/branch-policies#automatically-include-reviewers)
   as a required reviewer with the path filter `/*;!/Orders/*.xaml;!/Orders/*.cs`.
7. Install the hook of your agent from [samples/agent-guard](../agent-guard/README.md). It checks the `uip` commands of the agent.
8. Claude Code reads `CLAUDE.md`. If you use it, create one with the line `@AGENTS.md`.

The [hardening guide](../../docs/agent-hardening.md) has the reasons, the sources and settings for telemetry, identities and agents in a pipeline.

## Try it without UiPath software

You need Git, the .NET 10 SDK and a feed with `M.Super.Cli`. Without `uip`, the hook leaves out the Workflow Analyzer and says so.

```sh
cp -R samples/agent-guardrails /tmp/orders && cd /tmp/orders
git init -b main && dotnet tool restore --configfile checks/nuget.config && git config core.hooksPath .githooks
git add . && git commit -m "Add the project"
git switch -c change
sed 's/The import starts/The import starts now/' Orders/Main.xaml > new.xaml && mv new.xaml Orders/Main.xaml
git add . && git commit -m "Change the message" -m "Assisted-by: codex:gpt-5"
dotnet tool run super provenance check main HEAD
```

The check exits with 1 and prints an entry for `Orders/Main.xaml`. Add it to `.super/provenance.json`, fill in `reviewer`, commit the file and run
the check again. It exits with 0 until somebody changes the workflow again.

## What stops a change

| Check | Stops for |
| --- | --- |
| `super verify` | An entry point that starts work before Super Initialize |
| `uip rpa analyze` | A finding on the level Error or Critical, or an analysis that did not finish. The log names the rules only, because findings can hold business data. |
| `super digest` | A project that cannot be read. The outline becomes an artifact for the reviewer. |
| `super provenance check` | A file from an agent without a review of its last content. Runs in the pipelines only. |

Reports in `reports/` can hold business data. The pipelines keep the outline only.

The [tests](../../tests/Super.Cli.Tests/Provenance/GuardrailKitTests.cs) build a repository from this folder and run the hook and the
scripts of both pipelines with a stand-in for `uip`. No real pipeline has run them yet. See the
[open checks](../../docs/robot-compatibility.md#verify-the-guardrail-kit).
