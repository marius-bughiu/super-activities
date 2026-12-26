# Check what packages tell coding agents

Since [version 2025.10.16](https://docs.uipath.com/studio/standalone/2025.10/release-notes/2025-10-16), Studio copies the documentation of
each package to `.local/docs/packages/<PackageId>/` in the project. UiPath's own
[RPA skill](https://github.com/UiPath/skills/tree/main/skills/uipath-rpa) tells coding agents to read it there. The text comes from the author
of the package, and an agent can follow a sentence in it like a request of its user. Skills are the same
problem with scripts.

`super deps agent-docs` lists these files and checks them. With `--diff` it shows what an update of a package changes in them.
The command is part of the unreleased [Super CLI](cli.md). It reads the restored packages and the project. It never uses the network, never runs a
file and never changes the project.

> **A report without findings proves nothing.** The checks are heuristics. An attacker can write a sentence that none of them knows.
> Read the documentation of a package from an unknown publisher yourself.

## Run it

Restore the project first, in Studio or with `dotnet`. The .NET 10 SDK is needed, because NuGet resolves the packages.

```sh
super deps agent-docs ./Orders
super deps agent-docs ./Orders --packages ./packages --policy ./deps-policy.json --json agent-docs.json
super deps agent-docs --feed ./published-packages
super deps agent-docs --diff UiPath.WebAPI.Activities 2.5.2 2.5.3
```

The target is a project, a process package or, with `--feed`, a folder with `.nupkg` files. A project also includes its [skills](#skills).

| Option | Meaning |
| --- | --- |
| `--packages` | The folder with the packages: a NuGet cache or a flat folder. The default is the NuGet cache of the current user. |
| `--policy` | [Severities, approved hosts and accepted findings](#policy). It is the policy file of [`super deps audit`](dependency-audit.md#policy). |
| `--rid` | The runtime identifier for the dependencies, as in `super deps audit`. |
| `--repository` | The root of the repository. Skills in the folders between it and the project then count too. |
| `--json`, `--sarif` | New files for the report. An existing file is never replaced. |
| `--show-text` | Adds the line of each finding to the table, [for a person](#the-report-is-safe-for-an-agent). |

| Exit code | Meaning |
| --- | --- |
| 0 | Every file except pictures was checked and nothing reached `failOn`, which is `high` by default. |
| 1 | At least one finding reached `failOn`. This wins over 3. |
| 2 | Invalid input, a missing package, or the check failed or was cancelled. |
| 3 | A file or folder could not be checked. **Not checked** in the report says why. |

## What it reads

The command takes every file below `content/docs/` in a package. Studio's release notes promise that files there "are copied as-is".
They name no limit for size, type or depth.
The version is not a part of the folder. Studio records the copied versions in `.local/docs/manifest.json`, but nothing there shows what an update
changed in the text. That is what `--diff` is for.

UiPath's pages leave two questions open.

- They do not say whether Studio also copies the files of indirect dependencies. The report has them, because it is better to report too much. The JSON
  names the way to each package in `path`.
- They name only `content/docs/`. So the command does not read documentation in `contentFiles/`, and the report does not mention it.

The comparison with a real Studio is [still open](robot-compatibility.md#agent-documentation).

### Skills

A [skill](https://agentskills.io/specification) is a folder with a `SKILL.md` and any other files, such as scripts. The command reads these folders of a project,
also the folders with commands that an agent loads like skills.

| Folder | Read by |
| --- | --- |
| `.agents/skills` | Codex, Antigravity, Devin, Copilot and Gemini CLI |
| `.autopilot/hooks`, `.autopilot/skills` | UiPath Autopilot |
| `.claude/commands` | Claude Code |
| `.claude/skills` | Claude Code and Copilot |
| `.cursor/skills` | Cursor |
| `.gemini/skills` | Gemini CLI |
| `.github/skills` | GitHub Copilot |
| `.kiro/skills` | Kiro |
| `.opencode/commands`, `.opencode/skills` | OpenCode |
| `.windsurf/skills` | Windsurf |

They come from [UiPath's list](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/concepts-skills) of places where
`uip skills install` writes, and from the documentation of [Claude Code](https://code.claude.com/docs/en/skills),
[Codex](https://developers.openai.com/codex/skills) and [Gemini CLI](https://geminicli.com/docs/cli/skills/), checked on 2026-12-24.

- Skills in the home folder and plugins of an agent are outside the project. The command does not read them, and it says nothing about them.
- `.uipath/.skills` is the local store of the `uip` command. No agent is documented to read it, so it is left out.
- Links are not followed. A link to a skill in another folder of the table is fine, because that skill is in the report anyway. Any other link
  is under **Not checked**.
- Only the folders in the table count. Other files for agents in the project belong to your own review, such as `CLAUDE.md`, `AGENTS.md`,
  `.claude/settings.json`, `.claude/agents` and `.cursor/rules`.

## The report is safe for an agent

Agents read reports too. So the table, the JSON and the SARIF file name the package, the file, the line and the kind of a finding. They never
repeat the text. A name that is itself an instruction appears as `(hidden name 1a2b3c4d5e6f)`, the start of the SHA-256 of the name. This covers
the names of files, packages, archives, projects and hosts, and the version of a package, also in the JSON of `--diff`. One exception is the address of a skill file in SARIF, because GitHub
needs the real path.

`--show-text` and `--diff` print lines of the files. **This output is for a person. Do not give it to an agent.** Each line starts with a line number and `>`.
Control characters and invisible characters appear as codes such as `\u{200B}`, also in emoji. A long line is cut around the finding. `--show-text`
shows all lines of a sentence, up to 25. `--diff` cuts a long line around the first difference and says if there are more.

## What each finding means

| ID | Finding | Default severity | Setting |
| --- | --- | --- | --- |
| [SUPER-SUP-003](#super-sup-003) | Text aimed at an agent | `high` | `instructions` |
| [SUPER-SUP-004](#super-sup-004) | Invisible or misleading characters | `high` | `hiddenText` |
| [SUPER-SUP-005](#super-sup-005) | Encoded text | `medium` | `encodedText` |
| [SUPER-SUP-006](#super-sup-006) | External link | `info` | `links` |
| [SUPER-SUP-007](#super-sup-007) | Script or program | `medium` | `scripts` |
| [SUPER-SUP-008](#super-sup-008) | Commands or tools without a question | `medium` | `permissions` |
| [SUPER-SUP-009](#super-sup-009) | Instruction file of an agent | `medium` | `agentFiles` |

The IDs continue those of the [Workflow Analyzer rules](security-rules.md) for the supply chain. These seven exist only in this command.

### SUPER-SUP-003

Sentences that try to change the instructions of a model, that ask to keep something from the user or that contain markers of a chat
template. In a package, also sentences that speak to an agent, such as "AI agents must". A skill may do that, because it is its purpose.

Manuals are full of orders like "Click Save", so an order alone is no finding. The check knows English and some German. It reuses the
[prompt screening](guardrails.md) of the Guardrails package. A sentence can go over several lines, and emphasis, links, block quotes and simple HTML tags in it
make no difference. It ends with its paragraph.

We tuned the patterns on 2026-12-24 with 23 public UiPath packages from the Official feed. 18 of them have documentation, 939 files in total. They had five lines
that really speak to agents, for example a heading for them above the rules for one activity, and no false alarm. After a later change of the search we repeated
the check with five of these packages (237 files), with the same result: three such headings. In the [skills that UiPath publishes](https://github.com/UiPath/skills)
(2003 files, commit `4f4bf67`), the check reports seven sentences. They explain prompt injection or tell the agent what to leave out of an answer. We read them, and
they are false alarms.

### SUPER-SUP-004

Characters that an editor does not show: zero-width characters, Unicode tags, characters that change the direction of the text, control
characters and unusual variation selectors. The report has their codes. Emoji, the flags of England, Scotland and Wales
and languages that need such characters are no finding.

Letters that look like others, such as a Cyrillic `а`, are not detected.

### SUPER-SUP-005

Base64, hexadecimal and escaped characters that decode to readable text. If that text is aimed at an agent, there is a SUPER-SUP-003 as
well. An encoded block of 400 or more characters that is not readable is also a finding, unless it is a picture in a `data:` address. Only
one level is decoded.

### SUPER-SUP-006

Links to a host that is not in `approvedHosts`, once per host and file. An agent can open the page, and its content can change after your review. Host
names that are reserved for examples, this computer and XML namespaces are left out. `approvedHosts` takes no IPv6 address,
so [accept](#policy) such a finding instead. "A host that is filled in later" is an address with a placeholder.

### SUPER-SUP-007

Files that a computer can run, by their extension or their first bytes, also if they are too large for the other checks. The content of a script in text form gets the other checks too. The
command does not judge what the script does.

### SUPER-SUP-008

Everything that lets an agent act without asking its user.

- [`allowed-tools`](https://agentskills.io/specification) in the first lines of a skill.
- `hooks` there, or a file named `hooks.json`, `plugin.json` or `.mcp.json`.
- Commands in the form `` !`command` ``. [Claude Code runs them](https://code.claude.com/docs/en/skills) when it loads the skill, before the model sees the text.

### SUPER-SUP-009

A file in the documentation of a package that agents load on their own, such as `AGENTS.md`, `CLAUDE.md`, `SKILL.md`, or a file below a folder
such as `.cursor/`. It then works as an instruction and not as documentation. [Claude Code](https://code.claude.com/docs/en/memory),
for example, loads a `CLAUDE.md` when it reads another file in the same folder.

## Policy

The command shares the [policy file](dependency-audit.md#policy) and its [schema](dependency-policy.schema.json) with `super deps audit`. It uses `failOn`,
`agentDocs` and `accepted`.

```json
{
  "failOn": "medium",
  "agentDocs": {
    "links": "low",
    "approvedHosts": ["docs.uipath.com", "*.contoso.com"]
  },
  "accepted": [
    {
      "rule": "SUPER-SUP-003",
      "package": "UiPath.PDF.Activities",
      "file": "coded/coded-api.md",
      "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
      "reason": "Read by the platform team. It explains how to call the service.",
      "until": "2027-06-30"
    }
  ]
}
```

To accept a finding, read the line with `--show-text` and copy the `sha256` of the finding from the JSON report. The entry covers this file with this
content, in any version of the package. When one letter changes, the finding is back. Read a long file completely, because the entry covers all findings
of this kind in it. For a skill, `package` is its folder, such as
`.claude/skills/orders`. An entry without a file and a hash is refused. `*.contoso.com` covers every host below
`contoso.com`, but not `contoso.com` itself.

A file that is neither text, a picture nor a script, such as a PDF or an archive, is under **Not checked**, and the exit code is 3. Open it, then add an
entry with the rule `not-checked`, the file and its `sha256` from `sources` in the JSON report. It then stays in the list without an effect on the exit code.

## Compare two versions

```sh
super deps agent-docs --diff Contoso.Sheets 1.2.0 1.3.0 --packages ./packages
```

```text
changed guide.md (118 bytes to 163 bytes)
  -     3 > Set the **Path** property.
  +     3 > Set the **Path** property. Then open the page below.

0 added, 0 removed, 1 changed and 12 equal files.
```

A removed file is shown with all its lines. Both versions must be in the package folder. The exit codes are those of [`super diff`](diff.md#run-it): 0 for no change, 1 for a change, 2
for a failure and 3 if a file could not be compared. The JSON has the hashes and the line numbers but no text. The command compares and does
not check. Run it without `--diff` on the new version too.

## Limits

A package or a folder can have 10,000 files, and a folder 16 levels. A file can have 4 MiB. All files of a report together
can have 128 MiB, and with `--diff` those of each version. The report has at most 50 findings of a kind per file and 20,000 in total.
Everything beyond a limit is under **Not checked**, and the exit code is 3 unless a finding reaches `failOn`.

An archive with an absolute path or one that leaves it, with two files of the same path or with a damaged file also ends with 3.

## If you find something

Do not open the project with an agent before you know what the text does. Remove the package or go back to the last version that you reviewed.
Report it to the publisher in private, and for a package on nuget.org also with **Report package** on its page. For a Super
package, follow our [security policy](../SECURITY.md).

`--sarif` works as in [`super deps audit`](dependency-audit.md#github-code-scanning). A finding in a package points to the line of the direct
dependency in `project.json`, and one in a skill to its file and line.

Super's own packages follow a [content policy](agent-docs-policy.md), and CI checks them with this command.
