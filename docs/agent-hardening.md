# Harden automation projects that coding agents change

This guide is for teams that let Claude Code, Codex, Copilot, Cursor or another coding agent change UiPath projects. It names a source next to each
recommendation. We read all sources on 2026-12-24. The recommendations have no order of importance, but the first section matters most.

The [guardrail kit](../samples/agent-guardrails/README.md) has a repository with these settings. No setting here replaces a person who reads the change.
UiPath says so too: a coding agent [does not validate the compliance of generated code](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust).

## Make the checks count

| Do this | Why | Source |
| --- | --- | --- |
| Repeat every local check in CI | `git commit --no-verify` skips the `pre-commit` hook, and each clone has to turn it on. | [Git hooks](https://git-scm.com/docs/githooks#_pre_commit) |
| Make the pipeline a required check | A red pipeline stops nobody by itself. | [GitHub branch protection](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/about-protected-branches), [Azure Repos build validation](https://learn.microsoft.com/en-us/azure/devops/repos/git/branch-policies#build-validation) |
| Require a review from the owners of the checks | Otherwise a pull request can change the pipeline, the policy and the pinned tools that check it. | [CODEOWNERS for workflows](https://docs.github.com/en/actions/reference/security/secure-use), [Azure Repos reviewers](https://learn.microsoft.com/en-us/azure/devops/repos/git/branch-policies#automatically-include-reviewers) |
| Give the owners every file and free only the file types of a project | A new file can change a tool. `global.json` can name a folder with another .NET SDK, and npm prefers `npm-shrinkwrap.json` to `package-lock.json`. | [CODEOWNERS syntax](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/about-code-owners#codeowners-syntax), [`global.json`](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json#paths), [npm shrinkwrap](https://docs.npmjs.com/cli/v11/configuring-npm/npm-shrinkwrap-json) |
| Restore .NET tools with `--configfile` and a file that the owners review | Otherwise NuGet reads every `nuget.config` from the current folder up, and one of them can name another feed with a package of the same name and version. | [`dotnet tool restore`](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-restore#options) |
| Require a recorded review of each file from an agent | A later change then needs a new review. This is a declaration and no proof. | [Provenance](provenance.md) |
| Stop on analyzer findings with the level Error | `uip rpa analyze` ends with 0 in spite of errors unless you add `--stop-on-rule-violation`. | [`uip rpa analyze`](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-rpa-analyze) |
| Fetch the complete history for the provenance check | GitHub fetches one commit by default, and a new pipeline in Azure can do the same. | [actions/checkout](https://github.com/actions/checkout#usage), [`fetchDepth`](https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/steps-checkout) |
| Pin GitHub actions to a full commit SHA | A tag can move to other code. | [Secure use of GitHub Actions](https://docs.github.com/en/actions/reference/security/secure-use) |

## Install the UiPath CLI from a lockfile

In May 2026 a worm published [changed versions of more than 40 packages in the `@uipath` scope](https://snyk.io/blog/tanstack-npm-packages-compromised).
The packages of TanStack, where it started, even carried valid provenance, because the attacker used the real release pipeline. An installation that takes
the newest version gets such a package at once. A lockfile does not.

| Do this | Why | Source |
| --- | --- | --- |
| Commit `package.json` and `package-lock.json` with exact versions of `@uipath/cli` and its tools, and install with `npm ci` | `npm ci` installs what the lockfile says, never changes it and stops if both files disagree. | [`npm ci`](https://docs.npmjs.com/cli/v11/commands/npm-ci) |
| Set `ignore-scripts=true` in `.npmrc` | No package can run a script during the installation. | [npm configuration](https://docs.npmjs.com/cli/v11/using-npm/config#ignore-scripts) |
| Set `min-release-age` in `.npmrc`, for example to 7 days | An update takes no version that is younger. | [npm configuration](https://docs.npmjs.com/cli/v11/using-npm/config#min-release-age) |
| Route the whole scope through your registry proxy with `@uipath:registry=https://npm.example.com/` | You decide which versions exist. The CLI needs more than one package, so mirror `@uipath/*`. | [UiPath: restricted networks](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/install-and-set-up) |
| Set `UIPATH_CLI_DISABLE_VERSION_SYNC=1` | Otherwise the CLI looks for updates every day and can replace the pinned version. | [Installing UiPath CLI](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/installing-uipath-cli) |
| Set `UIPATH_CLI_DISABLE_AUTOINSTALL=true` and list each tool in `package.json` | Otherwise a command can install a missing tool past the lockfile. | [Managing tools and skills](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/managing-tools-and-skills) |
| Run `npm audit signatures` after an update | It checks the registry signatures and provenance of the installed packages. It cannot find a package that a real pipeline published for an attacker. | [`npm audit`](https://docs.npmjs.com/cli/v11/commands/npm-audit) |

npm replaces `https://registry.npmjs.org` in a lockfile with your registry by default, so the same lockfile works behind a proxy. See
[`replace-registry-host`](https://docs.npmjs.com/cli/v11/using-npm/config#replace-registry-host).

UiPath publishes the CLI under its own licence. Read `node_modules/@uipath/cli/LICENSE.txt` and decide for your organization. Our templates accept nothing for you.

## Install skills from a reviewed checkout

A skill is text that the agent follows and can contain scripts. Treat it like code.

| Do this | Why | Source |
| --- | --- | --- |
| Clone [UiPath/skills](https://github.com/UiPath/skills), check out a commit that you reviewed and run `uip skills install --agent <agent> --repo ./skills` | `--repo` accepts a local folder. Then nothing changes until you update your checkout. | [`uip skills`](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-skills) |
| Do not use `npx skills add` for a controlled setup | It takes the current state of the `main` branch. | [README of UiPath/skills](https://github.com/UiPath/skills#readme) |

`--branch` does not work with a local folder. Choose the commit with Git.

## Decide about telemetry

The CLI sends telemetry to an Application Insights resource of UiPath in West Europe by default. It contains the IDs of the signed-in user, the tenant and the organization, and
UiPath says that it is not anonymous. File contents, command lines and paths are not in it.
Choose one of these per environment and set it where the agent and the pipeline run.

| Policy | Setting | Source |
| --- | --- | --- |
| Send nothing | `UIPATH_TELEMETRY_DISABLED=1`. `true` works too. With `0` or another value the CLI still sends. | [Governance and trust](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust) |
| Keep the data in your own resource | `UIPATH_AI_CONNECTION_STRING` with the connection string of your Application Insights resource. Take it from the secret store of the pipeline. | [Governance and trust](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust) |

This concerns the CLI only. The agent and its model provider have their own terms and settings.

## Give each environment its own identity

An agent has no access of its own. It acts as the identity that the CLI is signed in with.

| Do this | Why | Source |
| --- | --- | --- |
| Create one External Application per environment, and give the agent the one for development only | A leaked or misused identity then ends at that environment. | [Governance and trust](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust) recommends a dedicated account with minimal permissions |
| Give it only the scopes that the job uses, such as `--scope "OR.Jobs"` | With an application scope the application can reach the data of that kind without a signed-in user. | [Managing external applications](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/managing-external-applications) |
| Use one identity per person or agent workload | UiPath records only the signed-in identity, so a shared one hides who did what. | [Governance and trust](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust) |
| Pass the secret as `--client-secret env.UIPATH_CLIENT_SECRET` | Then it is not in the command line. | [`uip login`](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-login) |
| Prefer federated sign-in with `--client-assertion` where the pipeline has an identity token | There is no secret to store. | [`uip login`](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide/uip-login) |

The checks in the kit need no sign-in. Leave the credentials out of the job that runs code from a pull request.

## Limit the agent

| Do this | Why | Source |
| --- | --- | --- |
| Keep the agent in approval mode on a developer's machine | It then asks before it runs a command or changes a file. | [Governance and trust](https://docs.uipath.com/coding-agents/standalone/latest/user-guide/governance-and-trust) |
| Install the [`super guard`](agent-guard.md) hook from the [agent templates](../samples/agent-guard/README.md) | It allows, asks or denies each `uip` command and records the decision. | [Agent guard](agent-guard.md) |
| Forbid the mode without questions with `permissions.disableBypassPermissionsMode: "disable"` in the managed settings of Claude Code | A project or a person cannot turn it on again. | [Claude Code permissions](https://code.claude.com/docs/en/permissions) |

### Claude Code in a pipeline

Start it with `--bare` and limit the run. [`--tools`](https://code.claude.com/docs/en/cli-reference) removes every other tool, `--allowedTools` lets the rest run without
a question, and `--max-turns` ends the run.

```sh
claude --bare -p "Summarize the change in digest.txt" --tools "Read" --allowedTools "Read" --max-turns 5
```

| Fact | Consequence | Source |
| --- | --- | --- |
| `--bare` skips hooks, skills, plugins, MCP servers and `CLAUDE.md` | A repository cannot start programs through them. Settings files and their permission rules still apply, so review `.claude/` too. | [Run Claude Code programmatically](https://code.claude.com/docs/en/headless) |
| Without `--bare`, `-p` runs the hooks of the repository and connects the servers in `.mcp.json` without asking | Never do this on a pull request from somebody you do not trust. | [Run Claude Code programmatically](https://code.claude.com/docs/en/headless) |
| `--bare` needs an API key and does not use a subscription login | Store `ANTHROPIC_API_KEY` as a secret of the pipeline. | [Run Claude Code programmatically](https://code.claude.com/docs/en/headless) |
| Hooks do not run with `--bare`, so **`super guard` does not run either** | Leave the `Bash` tool out with `--tools`, and give the job no UiPath credentials. | [Run Claude Code programmatically](https://code.claude.com/docs/en/headless) |
| `--permission-mode dontAsk` denies everything that no rule allows | Use it if the job needs the hooks and runs on trusted content without `--bare`. | [Permission modes](https://code.claude.com/docs/en/permission-modes) |

A pull request is untrusted text for an agent. A job that reads one should have no secret except the key of the model, and no right to write.

## What is not verified

We checked the options and variables against the documentation. The tests of the kit replace `uip` with a stand-in. The
[open checks](robot-compatibility.md#verify-the-guardrail-kit) name what somebody has to run with real tools.
