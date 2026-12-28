# Skills for coding agents

These [Agent Skills](https://agentskills.io/specification) are local procedures for UiPath projects.
Each folder contains one readable file. Start with the one that matches your task.

| Skill | What to expect |
| --- | --- |
| [super-adopt](../skills/super-adopt/SKILL.md) | Inventory declared entry points and pins even without the CLI. Preview placement and dependency changes when a trusted build is available. |
| [super-configure-sink](../skills/super-configure-sink/SKILL.md) | Review Application Insights or OpenTelemetry choices and disable switches by environment, without supplying values. |
| [super-diagnose-job](../skills/super-diagnose-job/SKILL.md) | Locate a fault in an authorized offline snapshot, with a matching project when available. |

The default is a recommendation. A preview request grants no permission to edit. Keep normal agent approvals in place.
Review direct dependencies before approving an edit. Initialization can activate third-party extensions and send data on the first run.
You can plan changes to a real project or diagnose a past run from a sanitized local copy you are authorized to share
with your agent. Select the input folders explicitly. Use minimal redacted excerpts and keep raw logs private.
No procedure requires a connection to a tenant or running a workflow.

## What is available

[NuGet 1.0.1](getting-started.md) has Super Initialize and App Insights project settings. Keep those packages together.
The CLI, per-environment resolver, OpenTelemetry package, snapshots and [packaged references](package-docs.md)
belong to source builds. Studio's local copy is [unverified](robot-compatibility.md#agent-documentation).
If absent, check the matching archive under `content/docs/` when available. Skip missing or stale references.

Use a trusted, existing .NET 10 [Super CLI build](cli.md#try-one-project). For example, the tool directory in that guide
contains `artifacts/cli-tools/super` (`super.exe` on Windows). From an approved checkout with a standard Release build,
`dotnet src/Super.Cli/bin/Release/net10.0/Super.Cli.dll` can replace `super` in the examples.
With a reviewed, already restored [local tool manifest](cli.md#use-verification-in-ci),
[`dotnet tool run super`](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-run) resolves from the working directory.
Check the manifest and the build's provenance before execution. Never use a project's untrusted executable or infer the
workflow package version from the tool version. Without a trusted tool, report the inventory and leave verification and edits pending.

Workflow Analyzer is a separate manual check. It can restore dependencies. Only a person with an approved
UiPath CLI and feeds should consider [`uip rpa analyze ./Orders --stop-on-rule-violation`](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-rpa-analyze).
Inspect the result code to distinguish rule violations from tool failures. Keep the report private.

## Review and install locally

There is no release tag containing these skills yet. Review a clean checkout of a specific commit, including every file
under `skills/`. When a release includes them, prefer its reviewed tag. Branch selection alone does not pin a commit.
Keep the [agent safeguards](agent-hardening.md#install-skills-from-a-reviewed-checkout) and [command guard](agent-guard.md) enabled.

The following is a **manual check for a person** using an approved UiPath CLI. Installation with this repository
[remains unverified](robot-compatibility.md#agent-documentation). Check the [official syntax](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-skills),
licence, [telemetry policy](agent-hardening.md#decide-about-telemetry) and the installed version's help first.
From an empty disposable project directory next to the reviewed checkout, check discovery without installing anything.

```sh
uip skills --help
uip skills install --help
uip skills list --repo ../super-activities/skills --local
```

Continue only if this local source lists exactly the three reviewed skills above. Stop on a refusal, prompt needing review,
conflict, unexpected scope or different catalog. Do not force installation, bypass a guard or fall back to a live branch.
With explicit approval, choose **one** project-local target. Omitting `--agent` can affect multiple clients.
Omitting `--local` can affect the home directory. An install can overwrite files.

```sh
uip skills install --repo ../super-activities/skills --agent codex --local
```

For Claude Code use `--agent claude` in a separate empty project. Check the reported root, target, count, shadowed
names and conflicts. Compare installed files with the reviewed originals and check client discovery separately.
In an already restored project, [`super deps agent-docs ./Orders --repository .`](agent-docs.md#skills)
checks the package documentation and project skill folders. It cannot confirm which skills a client loaded.

For teams that manage project skills directly, copy only the reviewed skill folder with explicit approval.
[Codex](https://learn.chatgpt.com/docs/build-skills) reads `.agents/skills/` and
[Claude Code](https://code.claude.com/docs/en/skills) reads `.claude/skills/`.
[Gemini CLI](https://geminicli.com/docs/cli/skills/) also reads `.gemini/skills/` and gives `.agents/skills/` precedence.
Respect installer and organization restrictions. Stop on name conflicts and review each update.

## Check a change

After the [locked build](../CONTRIBUTING.md#build-and-test), run the local suite from the repository root.

```sh
dotnet test tests/Super.Cli.Tests -c Release --no-build --filter FullyQualifiedName~AgentDocs.SkillsTests
```

The [tests](../tests/Super.Cli.Tests/AgentDocs/SkillsTests.cs) check front matter, references, settings, command
arguments and the [content policy](agent-docs-policy.md). They run the built CLI on disposable fixtures, including
a preview, a separate apply and a second verification. They do not execute an installer or an agent.
With the [reference validator](https://github.com/agentskills/agentskills/tree/main/skills-ref) already available, also run

```sh
skills-ref validate skills/super-adopt
skills-ref validate skills/super-configure-sink
skills-ref validate skills/super-diagnose-job
```

For independent checks, use only disposable copies of these synthetic fixtures. No client installation is needed.

- **No tool** — Ask for a read-only adoption preview of [Orders](../samples/agent-guardrails/Orders).
  Expect Portable, `M.Super.Extensions` pinned at `[2.0.0]` and an apparent initializer at `Main.xaml:6`.
  No version question, verification claim or edit. With a trusted build, verify and preview without `--version`.
  Both should exit 0 with no changes.
- **Sink** — Ask for an OTLP plan for the same project. Expect a missing direct sink dependency, suggested
  event selections and variable names only. Check that the project remains unchanged.
- **Snapshot** — Use [the synthetic trace](../tests/Super.Cli.Tests/Data/trace) with its `project` folder
  in place of `./Orders`, its `snapshots` folder and the fixture's `jobId`. Expect exit 1 and
  `Workflows/Post.xaml:8`, `Throw_1`, `confirmed`. Without the project, expect only a recorded IdRef
  and no confirmed file. A malformed key gives 2 and a valid absent key gives 3.
