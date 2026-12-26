# Check the uip commands of coding agents

`super guard` is a hook for coding agents. An agent calls it before each shell command. The guard
finds calls of the UiPath CLI, `uip`, looks each one up in a command table and answers allow, ask or
deny from a policy. It writes one audit record for each decision.

It starts no UiPath program, contacts no network and needs no sign-in.

> [!IMPORTANT]
> A hook is a guardrail against mistakes. It is not a security boundary. Read the [limits](#limits)
> and give the agent an identity that cannot do harm.

The [guardrail kit](../samples/agent-guardrails/README.md) adds checks before a commit and in CI, and the [hardening guide](agent-hardening.md)
covers the rest of the setup.

## Set it up

1. Install the [Super CLI](cli.md) so that `super` is on the `PATH` of the agent.
2. Merge the template of your agent from [samples/agent-guard](../samples/agent-guard) into its settings.
   The [sample guide](../samples/agent-guard/README.md) names the file for each agent.
3. If you need a [policy file](#policy-file), keep it where the agent cannot write.
   The [audit records](#audit-records) need a folder where it **can** write, because the guard runs under the account of
   the agent. Without `--audit` this is a folder of the account outside your project.
4. Test the hook in a terminal, then in the agent with a harmless command.

```sh
echo '{"session_id":"test","cwd":"/work/orders","hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"uip rpa publish"}}' \
  | super guard --agent claude-code
```

The answer has `"permissionDecision":"ask"`. No command runs.

| Option | Meaning |
| --- | --- |
| `--agent` | `claude-code`, `codex`, `copilot-cli`, `gemini-cli` or `antigravity`. Required. |
| `--policy` | [Policy file](#policy-file). Without it the [default policy](#classes-and-default-policy) applies. |
| `--audit` | Absolute path of the folder for the [audit records](#audit-records). The account of the agent needs write access. |

The command exits with 0 and puts the decision on standard output. If the options are wrong, the
input is unreadable, the policy is invalid or the record cannot be written, the answer is deny. Without
a known agent name the command prints its usage and exits with 2, which blocks the call in
Claude Code, Codex, Copilot CLI and Gemini CLI.

## Decisions

| Decision | When |
| --- | --- |
| No answer | The line does not call `uip`. The agent continues as usual and there is no record. |
| allow | The line holds only plain `uip` calls and the policy allows each of them |
| none | The policy allows each `uip` call, but the line does something else too, such as `cd`, a redirection, a wrapper or a variable. The agent uses its own permissions. |
| ask | The strictest call asks. The person decides. |
| deny | A call is denied, unknown or unreadable |

Several calls in one line take the strictest answer. An allow answer can skip the question of the
agent, so the guard gives it only when nothing else runs with the command.

### What the guard reads

For Bash, sh and zsh it reads quotes, escapes, comments, `;`, `&&`, `||`, `|`, `&`, subshells, command and process
substitutions, here-documents, redirections, assignments in front of a command, and `if`, `for` and `while`. For
PowerShell it reads quotes, backtick escapes, comments, the call operator, assignments, hash tables, statements such as `if`,
`foreach`, `switch`, `try` and `function`, script blocks, subexpressions and here-strings.

It finds `uip` by its full path, with a Windows extension, in any case, as `@uipath/cli` and behind
`env`, `sudo`, `command`, `exec`, `time`, `timeout`, `nice`, `nohup`, `xargs`, `find -exec`, `start`, `npx`, `npm exec`, `pnpm dlx`,
`yarn`, `bunx`, `node`, `bash -c`, `pwsh -Command`, `cmd /c` and `eval`. `uip orchestrator` is `uip or`.
An option of such a program that the guard does not know makes the line unclear, because its value could be the next word.

A line that names `uip` and that the guard cannot read is denied, or asked if the policy says so. Examples are
`case`, functions, `alias`, arithmetic, `${ uip ...; }`, which newer shells run, an encoded PowerShell command, a command name
in a variable, `ssh`, a script in another language and another package that gets the name, such as `npx some-tool uip`. So are
a variable that names `uip`, such as `PAGER='uip ...' git log`, `${X:=uip ...}` or `$path = (Get-Command uip).Source`, and a
value in a PowerShell function or method call. In `${X:-uip ...}` the guard reads the text as if it stood there without the variable.
Text about `uip` can also enter a variable through `read`, `for`, `select`, `set` or `$_`. The line is then
denied if a program that could run the text gets this variable.

In PowerShell the guard also denies `--%`, classes with methods and typographic quotes and dashes that PowerShell reads like plain
ones. A backtick continues a line only behind white space. Without it the line end becomes a part of the word, so the guard denies
such a line too.

Tell the agent to run `uip` as a plain command of its own. To look for `uip` first, it can run `Get-Command uip` or
`if (Get-Command uip) { ... }`.

[A test](../tests/Super.Cli.Tests/Guard/GuardShellTests.cs) runs the lines of the other tests in Bash, zsh and dash with a
stand-in for `uip` and lets PowerShell 7 and Windows PowerShell parse them. It fails when a shell makes a call that the guard did not find.

Some programs only print or search their arguments. `echo`, `grep`, `cat`, `which`, `Get-Command`, `git commit` and `gh pr create`
can mention `uip` without a decision. The guard follows the text that they print. `echo 'uip rpa publish' | sort` passes,
but the same text in a pipe to `ssh`, `node` or `python3` is denied, because these programs could run it. This also covers
paths, such as those from `command -v uip`, `Get-Command uip` and `find . -name uip`, the name of a file, as in
`wc -l uip`, and the message of `git commit`. The text of a search does not count, so `grep -rn uip docs | python3 count.py`
passes. An error message can quote the text, though. With `2>&1`, or with a file for the messages such as `2>errors.txt`, the
text counts like the output. With `2>/dev/null` it does not.
`awk` and `sed` can start programs, so only a plain `awk '{print $1}'` or `sed 's/a/b/'` passes.

`cmd.exe` reads quotes, comments and variables differently from Bash. If a line mentions `uip`, the text after `cmd /c` can
hold only plain words, paths and separators such as `&&`. Everything else is denied.

File names, numbers and conditions can mention `uip` only as a plain name. `test -x bin/uip` passes, but
`[[ 0 -eq 'x[$(uip ...)]' ]]` is denied, because Bash runs the text inside.

## Classes and default policy

| Class | Examples | Default |
| --- | --- | --- |
| `local` | `rpa analyze`, `rpa build`, `solution init` | allow |
| `read` | `or jobs list`, `or folders get`, `is connections list` | allow |
| `tenantWrite` | `or jobs start`, `or assets create`, `rpa remote exec`, `maestro flow debug` | ask |
| `publish` | `rpa publish`, `solution deploy run`, `or packages upload` | ask |
| `control` | `login`, `api`, `mcp serve`, `tools install`, `rpa run` | ask |
| `credentialRead` | `or assets get-asset-value`, `admin pat create` | deny |
| `destructive` | `or assets delete`, `admin tenants delete` | deny |
| Unknown or unreadable | A command that is not in the table | deny |

`local` commands read and write files of this machine. Some of them contact a feed or a UiPath service
to validate a project. `control` holds commands that change the sign-in or the CLI, run code of the
project or pass on any request. `uip ... --help` never needs a question.

The [command table](../src/Super.Cli/Guard/uip-commands.json) has 1,669 commands. It comes from UiPath's
[published catalog](https://github.com/UiPath/skills/blob/cd01d875673912f1dbb777f7de4d1209096d5f6f/assets/uip-catalog-snapshot.json)
of the help of all `uip` tools for versions 1.207 to 1.210, read on 2026-12-24. We compared it with 130 of the 348 pages of the
[2026.10 user guide](https://docs.uipath.com/uipath-cli/standalone/2026.10/user-guide), because the site refused the rest.
**The classes are our reading of names and descriptions, not a statement of UiPath.** Please report a command in the
wrong class. Commands of tools outside that catalog are denied.

The catalog has 21 entries whose help UiPath could not read. We took 19 of them, such as `codedagent run`, for single commands because
of their names. `coder` and `context-grounding` can have subcommands that we do not know, so the guard denies both with everything
after them. A policy can only change that for all unknown commands together, with `"unknown": "ask"`.

[CI compares the table](../tools/guard/check_commands.py) with the help of the installed `uip` and `rpa` commands on every
pull request and each night, and with the published catalog of all tools each week. It fails when a command is missing, or when the catalog has a new entry without
readable help.

## Policy file

```json
{
  "$schema": "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/agent-guard/policy.schema.json",
  "version": 1,
  "classes": { "tenantWrite": "deny" },
  "commands": { "or jobs start": "ask" },
  "unknown": "deny",
  "tenants": ["Development"],
  "folders": ["Shared/Agents"]
}
```

The [schema](agent-guard/policy.schema.json) describes each entry. Only `version` is required. A class that is left out
keeps its default.

- **`commands`** names one command or a group. The longest name wins over its class, so a rule for
  `or jobs` also covers `or jobs start` unless that has its own rule.
- **`unknown`** is `deny` or `ask`. There is no way to allow unknown commands.
- **`tenants`** requires `--tenant` with one of these names on each command outside `local` and `control`.
- **`folders`** requires a folder option with one of these paths, keys or IDs on each command that changes
  something, publishes or reads a credential. A read can leave the folder out, but cannot name another one
  or use `--all-folders`.

With tenants or folders the guard refuses every option with `tenant` or `folder` in its name that it does
not know, because it could reach more than one of them. It also refuses variables in arguments, `--profile`,
`--organization`, short options with `t` or `f`, `UIPATH_` variables and an environment variable in front of
the call. Write these options directly after the command. A command without a `--tenant` option then fails in
`uip`. The documentation of `uip or`, `solution`, `admin` and `platform` describes that option.

A file with a syntax error, a duplicate or unknown entry, or a command that is not in the table is invalid. The guard
then denies every `uip` command and says what is wrong.

An agent that can write the policy file can change it. Keep it outside the project or protect it with the
permissions of the operating system. The [signed policy](signed-policy.md) for robots
does not cover this file.

## Audit records

Each decision about `uip` adds one line to `super-agent-<UTC date>.jsonl`. Without `--audit` the folder is
`Super/agent-audit` in the local data folder of the user, for example `~/.local/share` on Linux,
`~/Library/Application Support` on macOS and `%LOCALAPPDATA%` on Windows. The guard never deletes these files. If it
cannot write a record, it denies the command. The agent can therefore change the records too, so forward them if you need
evidence. See [local artifacts](security/local-artifacts.md#agent-audit-files) for permissions and retention.

A record uses the [security event envelope](telemetry/security/1.2.0.md#agent-commands), version 1.2.0, with the
agent, session, folder, Git commit, command, class, decision and rule. This is the
[published example](telemetry/security/examples/agent.json) without its common fields.

```json
{
  "io.github.marius_bughiu.super.agent.name": "claude-code",
  "io.github.marius_bughiu.super.agent.command": "uip rpa publish --folder-path Finance --description ***",
  "io.github.marius_bughiu.super.agent.command_class": "publish",
  "io.github.marius_bughiu.super.agent.decision": "ask",
  "io.github.marius_bughiu.super.agent.rule": "class: publish"
}
```

The record holds the words of the command, the names of options and the values of options that name a tenant, a folder,
a project, a key, a profile or a format. The first argument stays if it is an ID or the path of a project file. `***` replaces
every other value and argument. Values that look like a
[known secret](security-rules.md#recognized-formats) are hidden too. The guard records what it answered. It does not know whether the
person agreed or whether the command ran.

## Agents

We read these pages on **2026-12-24** and tested the payloads and answers they describe.
**No agent has run the guard yet.** The [open checks](robot-compatibility.md#verify-the-agent-guard) say what to try.

| Agent | Hook | ask | If the hook fails or times out |
| --- | --- | --- | --- |
| [Claude Code](https://code.claude.com/docs/en/hooks) | `PreToolUse` on `Bash`, `PowerShell` and `Monitor`, and `PreSkillShellCommand` | Asks. The guard denies the command of a skill, because that hook can only block. | The command runs, unless `onFailure` is `block`. This needs 2.1.295 or later. The template sets it. |
| [Codex](https://learn.chatgpt.com/docs/hooks) | `PreToolUse` on `Bash` | Not supported. The guard denies. | The command can run |
| [Copilot CLI](https://docs.github.com/en/copilot/reference/hooks-configuration) | `preToolUse` on `bash` and `powershell` | Asks. Copilot denies in autopilot and in the cloud agent. | An error or a missing `super` denies. After a timeout the command runs. |
| [Gemini CLI](https://github.com/google-gemini/gemini-cli/blob/main/docs/hooks/reference.md) | `BeforeTool` on `run_shell_command` | Not documented. The guard denies. | Exit code 2 denies. After another error the command runs. |
| [Antigravity](https://antigravity.google/docs/hooks) | `PreToolUse` on `run_command` | Asks, also after an earlier "Always Allow" | The command runs |

- The templates add a fallback for a missing `super` where the agent would continue. Nothing covers a timeout in Codex,
  Copilot CLI, Gemini CLI and Antigravity.
- The Monitor tool of Claude Code runs shell commands too. A hook for `Bash` covers them only from version 2.1.314 on, so the
  template names the tool. `PreSkillShellCommand` covers the commands that a skill or a slash command inserts. It needs version
  2.1.332. Older versions ignore it and run these commands without the guard. After a deny the skill starts without the output.
- Codex asks you to [trust a new or changed hook](https://learn.chatgpt.com/docs/hooks) with `/hooks` before it runs.
- Codex, Gemini CLI and Antigravity do not name the shell. On Windows the guard reads their commands as Bash and as PowerShell
  and takes the stricter answer. It does not know the quoting rules of `cmd.exe`.
- The Copilot cloud agent loads `.github/hooks/*.json` from the repository and uses only entries with `bash` or `command`, so the
  template has a `command`. `super` must be installed there. [Setup steps](https://docs.github.com/en/copilot/how-tos/use-copilot-agents/coding-agent/customize-the-agent-environment)
  do that when Copilot runs on GitHub Actions. They do not apply to sessions in a cloud sandbox. Without `super` Copilot denies every shell command, there and on the machine of each person who uses the repository.
- Antigravity documents hooks for its App, CLI and IDE and for the IDE extensions. The guard answers `force_ask`, because `ask` there
  respects an earlier "Always Allow". An answer that a version does not know counts as a failure, and then the command runs. The page does
  not say which version introduced `force_ask`. Update Antigravity and test the question first.

The answer takes about 0.1 seconds, mostly for the start of .NET. [A test](../tests/Super.Cli.Tests/Guard/GuardLatencyTests.cs)
fails when the 95th percentile of 40 starts reaches 500 ms on a CI runner. A command that is longer than 256 Ki characters or takes
more than 10 seconds to read is denied. Some agents run the command when a hook takes too long. So the guard denies it if the agent
does not end its input within 5 seconds, and after 20 seconds in any case, for example if the policy is on a network share that
does not respond. Then there can be no record. The templates give the hook 30 seconds. Keep a limit of your own above 20 seconds.

## Limits

- **The guard sees only the text of the command.** A script file, a package script, a build step, an alias from a
  profile, a copy of `uip` under another name, or text that is encoded, built from variables or read from a file can call
  `uip` unseen.
- **It covers only the shell tools of the agent.** MCP servers, including `uip mcp serve`, file edits and requests to the
  Orchestrator API pass by. So does the older Python command `uipath`.
- **Users can turn hooks off.** Use the managed settings of the agent if your organization must enforce them.
- **Names are not proof.** The guard does not check which program `uip` is, which tenant the session uses or what a project
  does when `uip` runs it.

Limit the identity instead. Sign `uip` in with an [external application](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/configuring-access-for-external-apps)
that has only the scopes it needs, and give it a role in development folders only. Keep production credentials off the
machine of the agent.

## Change the command table

1. Run `python3 -B tools/guard/check_commands.py --published` to list new commands.
2. Read the description of each command and add it to one class in `uip-commands.json`. Choose the stricter class
   when in doubt. Keep each list sorted, and keep retired names while a supported `uip` version has them.
   Add an entry without readable help to `withoutHelp` too. If it can have subcommands, list it there as a group and give it no class.
3. Update `cliVersions` and `checked`, then run the [guard tests](../tests/Super.Cli.Tests/Guard).
