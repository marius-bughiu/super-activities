# Skills for coding agents

The folder [skills](../skills) has instructions that a coding agent can follow when it works on a UiPath project with Super.
They use the open [Agent Skills](https://agentskills.io/specification) format, so Claude Code, Codex and other agents can read them.

| Skill | Use it to |
| --- | --- |
| [super-adopt](../skills/super-adopt/SKILL.md) | Add Super Initialize and its package to a project and check the result |
| [super-configure-sink](../skills/super-configure-sink/SKILL.md) | Send telemetry to Application Insights or OpenTelemetry, with a destination per environment |
| [super-diagnose-job](../skills/super-diagnose-job/SKILL.md) | Find the exception, the file and the activity of a failed job |

A skill is text without scripts. None of them asks an agent to publish, to change Orchestrator, to handle a secret or to commit without a
review. This is an instruction and no protection. Use the [guard for `uip` commands](agent-guard.md) and the
[hardening guide](agent-hardening.md) too.

> **Nothing here is released yet.** The skills need the [`super` command](cli.md#try-one-project), which you build from this repository, and Super
> packages of the same revision on your feed. The newest version on NuGet.org is 1.0.1, which does not match the skills.

## Install them

A skill can change what an agent does in your project. Read the three files first, and take them from a commit that you reviewed.
There is no release tag with the skills yet.

1. Clone this repository and check out the commit.

   ```sh
   git clone https://github.com/marius-bughiu/super-activities.git
   git -C super-activities checkout <commit>
   ```

2. Copy the skills to the folder that your agent reads. The commands start in the root of the repository of your automation, with the clone next to it.

   For [Claude Code](https://code.claude.com/docs/en/skills):

   ```sh
   mkdir -p .claude/skills
   cp -R ../super-activities/skills/super-* .claude/skills/
   ```

   For [Codex](https://learn.chatgpt.com/docs/build-skills?surface=cli):

   ```sh
   mkdir -p .agents/skills
   cp -R ../super-activities/skills/super-* .agents/skills/
   ```

3. Commit the copy, so that your team gets the same text and reviews each update. For your own use in all projects, copy to `~/.claude/skills` or
   `~/.agents/skills` instead.
4. Check the project. `super deps agent-docs` [reads the skills in it](agent-docs.md#skills) and the documentation of its packages. Restore the project first.

   ```sh
   super deps agent-docs ./Orders --repository .
   ```

   It lists the links of the skills to this repository with the severity `info`. That is expected.

Then ask for the task in your own words, such as "Add Super to the project Orders". You can also name the skill, with `/super-adopt` in Claude Code
or `$super-adopt` in Codex.

[Other agents](agent-docs.md#skills) read other folders. `uip skills install` of the UiPath CLI can also
[install from a local folder](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-skills) with `--repo`. We have
[not run it](robot-compatibility.md#agent-documentation) with this repository.

To update, check out a newer commit, copy the folders again and look at the difference in Git. To remove a skill, delete its folder.

## Change a skill

Each skill is one short `SKILL.md`. The [tests](../tests/Super.Cli.Tests/AgentDocs/SkillsTests.cs) stop a skill that is out of date. They

- check the front matter against the format
- read every code block. A command belongs into a block with the language `sh` or `powershell`, or into backticks in a sentence. The only other
  language is `text`, for variables with their values.
- accept only `super`, `uip` and three Git commands, without a redirection or a second command in the same line
- compare each `super` command and option with the help of the command, and run the commands on a sample project
- look up each `uip` command in the [command table](agent-guard.md#classes-and-default-policy) and accept only those that work on this
  machine or read. The one exception is a command for a person to start the debugger.
- compare variables, settings, packages, message codes and links with the code and the guides
- run `super deps agent-docs` with the [content policy](agent-docs-policy.md) of this repository. Any finding fails.

Rule 2 of that policy is for package documentation. A skill may speak to an agent, because a person installs it on purpose.
