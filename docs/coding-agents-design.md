# How the coding agent activities work

This page is for maintainers of [M.Super.CodingAgents.Activities](coding-agents.md).

## Documentation that was read

Nobody has run these command lines with a real agent. They come from these pages, read on 26 December 2026. The newest releases were Claude Code
2.1.358 and Codex 0.180.0. Compare them again before a release.

| Agent | Pages |
| --- | --- |
| Claude Code | [Run programmatically](https://code.claude.com/docs/en/headless), [CLI reference](https://code.claude.com/docs/en/cli-reference), [permissions](https://code.claude.com/docs/en/permissions), [result message](https://code.claude.com/docs/en/agent-sdk/typescript), [costs](https://code.claude.com/docs/en/agent-sdk/cost-tracking), [variables](https://code.claude.com/docs/en/env-vars) |
| Codex | [Non-interactive mode](https://learn.chatgpt.com/docs/non-interactive-mode), [configuration reference](https://learn.chatgpt.com/docs/config-file/config-reference), and the source of the [options](https://github.com/openai/codex/blob/main/codex-rs/exec/src/cli.rs) and [events](https://github.com/openai/codex/blob/main/codex-rs/exec/src/exec_events.rs) |

## Options of Claude Code

[ClaudeCodeCli](../src/Super.CodingAgents.Activities/Agents/ClaudeCodeCli.cs) builds the command line.

| Option | Reason |
| --- | --- |
| `--bare` | No hooks, skills, MCP servers and `CLAUDE.md`. |
| `--setting-sources user` | `--bare` still reads the settings files of the project with their variables and permissions. |
| `--strict-mcp-config` | No MCP server from a settings file. |
| `--disable-slash-commands` | A prompt that starts with `/` stays text. |
| `--tools` | Only the named tools exist. None of them runs a program. |
| `--permission-mode dontAsk` or `acceptEdits` | `dontAsk` refuses what would ask. `acceptEdits` permits changes in the working folder. We do not use `plan`, because it can still run commands. |
| `--output-format stream-json --verbose` | One JSON object for each line, and the last `result` has the answer. |
| `--no-session-persistence` | Missing only with **Keep sessions**, which **Continue session** needs. |

A failed API request is a `result` with the subtype `success` and `is_error: true`. The exit code alone would not say why.

## Options of Codex

[CodexCli](../src/Super.CodingAgents.Activities/Agents/CodexCli.cs) builds the command line.

| Option | Reason |
| --- | --- |
| `-C` with the working folder | Without it a continued session works in the folder of its first run. It has to be before `resume`. |
| `--sandbox read-only` or `workspace-write` | Always explicit. |
| `--ignore-user-config`, `--ignore-rules` | No settings of the user. Codex then trusts no folder and ignores `.codex` in it. |
| `--skip-git-repo-check` | The scope already names the folder. |
| `approval_policy=never` | Refuses what needs an approval. It does not turn off the sandbox. |
| `web_search=disabled` | A search could carry data away. |
| `features.apps=false` | The connectors of a ChatGPT account are on by default. They reach mail and documents outside the machine, and tools that only read need no approval. |
| `project_doc_max_bytes=0` | No `AGENTS.md`, like `--bare` of Claude Code. |
| `shell_environment_policy` | Commands of the agent get only basic variables without KEY, SECRET and TOKEN in the name. The default of Codex passes on all. |
| `--ephemeral` | Missing only with **Keep sessions**, which **Continue session** needs. |

A command of the agent runs under the same account. On Linux it may be able to read the environment of its parent, with the API key. Use a key with a spending limit.

Codex reports an attempt that it repeats as `error`. Only `turn.failed`, the exit code or a missing `turn.completed` is a failure.

## Rules of the code

- The prompt goes to standard input. Other users can read arguments, and `cmd.exe` would change them.
- A model name cannot start with a hyphen, and a session has to be a UUID. Both can come from outside and would otherwise add an option.
- [AgentFolder](../src/Super.CodingAgents.Activities/AgentFolder.cs) follows each link in the path of the working folder and in the path of the home folder before it compares them. .NET alone follows only the last part of a path.
- The API key and the secret variables are removed from the text of the agent in an exception, also if they are short. No text of the agent goes to a log, because it can repeat a part of the prompt.
- [AgentRun](../src/Super.CodingAgents.Activities/AgentRun.cs) owns the process and the audit record. It ends the whole process tree on
  every way out. An abort closes the record with what the agent has reported until then.
- [AgentCli](../src/Super.CodingAgents.Activities/Agents/AgentCli.cs) is all that a new agent needs. It is internal, because the options decide about safety.
- The [stand-in](../tests/Super.CodingAgents.TestAgent) knows no agent. The prompt tells it what to write, so a test decides what the agent says.

## Left out

- **Transcripts.** They contain the files that the agent read. They need a decision about protection and retention first.
- **A list of changed files.** Claude Code reports none. Compare the folder in the workflow.
- **Other agents** and an interface for other packages.
- **[Human approval](https://github.com/marius-bughiu/super-activities/issues/42)** of a plan.
- **The version of the agent** in the audit record. Reading it needs one more start of the program.
