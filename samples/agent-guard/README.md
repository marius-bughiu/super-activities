# Hook templates for coding agents

These files connect [`super guard`](../../docs/agent-guard.md) to a coding agent. They need `super` on the
`PATH` of the agent. Merge the entries into your settings by hand and keep the entries that are already there.
Start the agent again and review its hooks.

| Agent | Template | Project file | User file |
| --- | --- | --- | --- |
| Claude Code 2.1.295 or later | [claude-code.settings.json](claude-code.settings.json) | `.claude/settings.json` | `~/.claude/settings.json` |
| Codex | [codex.hooks.json](codex.hooks.json) | `.codex/hooks.json` | `~/.codex/hooks.json` |
| Copilot CLI and cloud agent | [copilot-cli.hooks.json](copilot-cli.hooks.json) | `.github/hooks/super-guard.json` | `~/.copilot/hooks/super-guard.json` |
| Gemini CLI | [gemini-cli.settings.json](gemini-cli.settings.json) | `.gemini/settings.json` | `~/.gemini/settings.json` |
| Antigravity | [antigravity.hooks.json](antigravity.hooks.json) | `.agents/hooks.json` | `~/.gemini/config/hooks.json` |

To add a policy or an audit folder, append `--policy` and `--audit` with absolute paths to the command or to `args`.
[policy.json](policy.json) is an example that limits the agent to one tenant and one folder. Put it where the agent cannot write.
The audit folder is different. The guard runs under the account of the agent and denies every `uip` command if it cannot write there.

The template for Claude Code has two entries. `PreSkillShellCommand` is for the commands that a skill inserts and needs 2.1.332 or
later. Older versions ignore it.

Codex, Gemini CLI and Antigravity continue when a hook cannot start. Their templates therefore end in a second command
that blocks. The Gemini CLI and Antigravity templates are for macOS and Linux. On Windows, Antigravity uses `cmd.exe`, which
prints the single quotes of the template. Remove them there. The shell of a Gemini CLI hook on Windows is not verified.

A file in `.github/hooks` also applies to the Copilot cloud agent. Before you commit the template, install `super` there with
[setup steps](https://docs.github.com/en/copilot/how-tos/use-copilot-agents/coding-agent/customize-the-agent-environment),
which apply only when Copilot runs on GitHub Actions. Without `super` Copilot denies every shell command.

## Permissions for Claude Code

[claude-code.permissions.json](claude-code.permissions.json) is a stricter version of the
[allowlist that UiPath suggests](https://github.com/UiPath/skills/blob/main/commands/install-permissions.md). Use it together with the
hook. Claude Code still applies its ask and deny rules after an allow answer of a hook.

- UiPath's list allows `uip rpa *`. This one allows only commands on local files. `uip rpa publish`, `uip rpa remote`,
  `uip rpa run`, `uip rpa debug` and `uip rpa uia` ask.
- Commands that print credentials are denied, and so are a few that delete.
- `uip is *` and `uip or folders *` are replaced by single commands that read.

Remove `Bash(uip rpa *)`, `Bash(uip is *)` and `Bash(uip or folders *)` if they are in your settings. An allow rule for a
group would still cover the commands that this template leaves out.

No agent has run these files yet. The [guide](../../docs/agent-guard.md#agents) lists the documentation behind them.
