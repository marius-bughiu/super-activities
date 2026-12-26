# Provenance and reviews of agent changes

`super provenance check` answers one question: does every file that a coding agent wrote or changed in this range of
commits have a recorded review of exactly this content?

> [!IMPORTANT]
> This records intent. It proves nothing. An agent or a person can leave out the trailer, and a person can enter a
> review without reading the file. A hook on a developer's machine can be skipped. The record gets its value from a required check in CI
> and from branch rules that the author cannot change. See the [hardening guide](agent-hardening.md).

The [guardrail kit](../samples/agent-guardrails/README.md) is a small repository with everything on this page.

## Check a pull request

```sh
super provenance check origin/main HEAD
```

| Option | Meaning |
| --- | --- |
| `<base>` | A version without the change, such as the target branch or the tag of the last release. Without it the whole history of `<head>` is checked. |
| `<head>` | The version to check |
| `--repository` | A folder in the repository. Default is the current folder. |
| `--squashed` | Also accept reviews from commits that name an agent. See [squash merges](#merges-and-other-cases). |
| `--format` | `text` or `json` |
| `--output` | A new file for the report. An existing file is never overwritten. |

| Exit code | Meaning |
| --- | --- |
| 0 | Every such file has a review, or there is no such file |
| 1 | A review is missing. The report has the file, the reason and an entry to paste. |
| 2 | Nothing was decided: wrong options, a shallow clone, no common commit, an empty range, an invalid provenance file or missing objects |

The check runs offline and reads committed content only. It starts Git without hooks, filters or a network connection. A
required check must fail for 1 and 2.

| Pipeline | Range |
| --- | --- |
| GitHub Actions on `pull_request` | `HEAD^1 HEAD^2` with `fetch-depth: 0`. GitHub [checks out the merge](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#pull_request) of the pull request. |
| Azure Pipelines on a pull request | `origin/<target branch>` and `System.PullRequest.SourceCommitId` with [`fetchDepth: 0`](https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/steps-checkout) |
| Before a release | The tag of the last release and `HEAD` |

Two branches can change the same file, and the merged file then has content that nobody reviewed. Require branches to be up to
date before merging, or check the range of the release as well. The same is true for an entry that only the target branch has. The check of
your branch does not see it until you merge the target branch into yours.

## Which files come from an agent

A file needs a review if it changed in the range, still exists and one of these is true.

- A commit in the range that names an agent wrote or changed it, also under an earlier name.
- `.super/provenance.json` has an entry for its path, at the start or at the end of the range, also under an earlier name. Removing the entry does not
  help.

The start of a range is the last commit that `<base>` and `<head>` have in common.

A file with the same content as at the start needs no review, also if its executable bit changed. `.super/provenance.json` itself
needs none either.

### Trailers

A commit names an agent if its author, its committer or a line of its message does. We recommend one line in the last paragraph:

```text
Assisted-by: claude-code:claude-opus-5-6
```

| Line | Names an agent |
| --- | --- |
| `Assisted-by: <agent>:<model>` | Always, also for an agent that the table below does not know |
| `Generated-by: <tool> <version>` | Always. This is one of the two forms that the [Apache Software Foundation](https://www.apache.org/legal/generative-tooling.html) recommends. |
| `Co-authored-by`, `Co-developed-by`, `Signed-off-by` | If the name or the address belongs to a known agent |
| Trailers of a tool, such as `Claude-Session` or `Agent-Logs-Url` | Always |

`Assisted-by` comes from the Linux kernel, which introduced it as `AGENT_NAME:MODEL_VERSION` in January 2026, shortened it to `Assisted-by: LLM`
in August and [removed it in October](https://git.kernel.org/torvalds/c/1e035297ffda) because a missing line says nothing. The same is true here.
We keep the form because it needs no address and says which model was used.

The check looks at every line of the message without regard to case, because a squash merge can carry the lines of its commits in the
middle. `Reviewed-by` is no review for this check, because it does not say which content somebody saw.

Agents write different lines by default. The check knows these. The data is
[known-agents.json](../src/Super.Cli/Provenance/known-agents.json) with a source and a date for each agent.

| Agent | By default | Checked |
| --- | --- | --- |
| Claude Code | [`Co-Authored-By: <model> <noreply@anthropic.com>`](https://code.claude.com/docs/en/settings-reference#attribution-commit). Cloud sessions add `Claude-Session`. The [GitHub Action](https://github.com/anthropics/claude-code-action/blob/main/action.yml) is the author `claude[bot]`. | 2026-12-24 |
| Codex | [`Co-authored-by: Codex <noreply@openai.com>`](https://github.com/openai/codex/blob/main/codex-rs/ext/git-attribution/src/world_state.rs) when the workspace has attribution on | 2026-12-24 |
| GitHub Copilot | [`Co-authored-by: Copilot`](https://docs.github.com/en/copilot/reference/copilot-cli-reference/cli-config-dir-reference) in the CLI. The cloud agent is the author and adds [`Agent-Logs-Url`](https://github.blog/changelog/2026-03-20-trace-any-copilot-coding-agent-commit-to-its-session-logs). | 2026-12-24 |
| Cursor, now Grok Build | [`Made with Cursor`](https://docs.grok.com/build/agents-window/help/integrations/git). Users also report `Co-authored-by: Cursor <cursoragent@cursor.com>`. | 2026-12-24 |
| Gemini CLI | Nothing that we found in its [prompt](https://github.com/google-gemini/gemini-cli/blob/main/packages/core/src/prompts/snippets.ts). Use `Assisted-by`. | 2026-12-24 |
| Antigravity | A user reports [`Antigravity <antigravity@google.com>`](https://itnext.io/how-ai-invited-a-stranger-into-my-private-repository-82c0217abf9b). We found no documentation. Use `Assisted-by`. | 2026-12-24 |

The check also knows the GitHub apps of these agents, such as `chatgpt-codex-connector[bot]`, `cursor[bot]` and
`gemini-code-assist[bot]`. An app can be the author of a commit or the co-author of a suggestion that a person accepted. Other bots, such
as Dependabot, are no coding agents for this check.

A person can turn each of them off. Tell agents in `AGENTS.md` to write `Assisted-by`, as the
[kit](../samples/agent-guardrails/AGENTS.md) does.

## Record a review

`.super/provenance.json` lies in the root of the repository.

```json
{
  "$schema": "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/provenance.schema.json",
  "version": 1,
  "files": [
    {
      "path": "Orders/Main.xaml",
      "sha256": "a163cb2c44e87ff070faaf632c08dba417cec672f7f06c628674eef138d3ff90",
      "agent": "claude-code",
      "model": "claude-opus-5-6",
      "reviewer": "employee-1042",
      "reviewed": "2026-12-24"
    }
  ]
}
```

| Property | Meaning |
| --- | --- |
| `path` | From the root of the repository with forward slashes, exactly as Git stores it |
| `kind` | Optional: `file`, `link` or `submodule`. Without it the entry is for an ordinary file. |
| `sha256` | SHA-256 of the [committed content](#the-hash) in lower case |
| `agent` | Who wrote or changed the file |
| `model` | Optional |
| `reviewer` | Optional. Without it the entry only says that the file comes from an agent. |
| `reviewed` | Optional day of the review, such as `2026-12-24`. The check does not compare it with anything. |

The [schema](provenance.schema.json) has every rule. A new optional property does not change the version, so the check accepts unknown
properties. It refuses another version.

1. Read the change. [`super diff`](diff.md) shows it without layout data.
2. Run the check. It prints an entry for each file.
3. Add the entry, fill in `reviewer` and commit it **yourself**, without an agent. The commit must not name one.

An entry counts as a review if all of these are true.

- Its path, its kind and its hash are those of the file. Every later change and every new name needs a new entry.
- Its reviewer is no agent and no placeholder. It is not the `agent` of any entry, not the `model` of an entry for the same file and
  no agent that a commit of the range names, also if the report shows another one. The name and the address of
  `Name <address>` both count, and so does the agent of `agent:model`.
- A commit without an agent added it, or it was there at the start of the range.

Keep old entries or remove them. Both work. If two branches add entries, keep both sides of the conflict.

> [!NOTE]
> **The name of a reviewer is personal data.** It stays in the history of the repository and in every clone, also after you delete the
> entry. Use an ID that only your organization can resolve, such as a personnel number, if names must not stay there. The author of a
> commit is in the history as well.

### The hash

The hash covers the bytes that Git stores, not the working copy. Git can write other line ends into the working copy on each machine, so
hashing that file gives different results on Windows and Linux. For a committed file, this prints the same value as the check:

```sh
git cat-file blob HEAD:Orders/Main.xaml | sha256sum
```

macOS has `shasum -a 256` for this.

A symbolic link has the hash of its target, and a submodule that of its commit ID, both without a line break. Their entries need
`"kind": "link"` or `"kind": "submodule"`, which the check prints. So a review of a file never covers a link with the same bytes. Files in Git LFS
have the hash of their pointer, which contains the SHA-256 of the content.

## Merges and other cases

| Case | Result |
| --- | --- |
| Merge commit | Counts for files that differ from every parent, such as a conflict resolved by hand. It also counts for files where the merge kept one side and left out what the other side had changed since the common commit, as `git merge -s ours` and `git checkout --ours` do. An agent that merges the target branch without such a file wrote nothing. The check compares whole files. So a file needs a review too if the side that was kept already had the change of the other one. |
| Several common commits | A file needs no review if one of them has the same content. |
| Squash merge | One commit has the change, the trailers and the reviews. Its reviews do not count without `--squashed`, because the commit of an agent can look the same. Use `--squashed` only for a branch whose pull requests were all checked. |
| Squash merge without the trailers | Files with an entry still count as an agent's. The others look like the work of a person. |
| Revert | Back at the content of the start, the file needs no review. A revert of an older change is a change. |
| Renamed file | Stays an agent's file, also if only an entry says so. The entry must have the new path. Git finds a rename by similar content, so a file that also changed a lot can count as new. |
| New file under an old name | A mark follows only the file that has it. If a person renames `A.xaml` to `B.xaml` and an agent then edits a new `A.xaml`, `B.xaml` needs no review. A rename on another branch counts, because a merge can bring both together. An entry stands for the version with its hash. If no version has it, every rename counts. |
| File moved over an existing one | Git reports no rename. The check follows it if the content is exactly the same. |
| Deleted file | Listed in the report without a failure, because there is no content to review |
| Shallow clone | Exit code 2, always. Otherwise missing commits would look like a clean result. |
| Partial clone without the needed objects | Exit code 2. The check downloads nothing. |
| No common commit | Exit code 2. Check `<head>` alone, or name another start. |
| File name that is not valid UTF-8 | Exit code 2 if an agent changed the file, because JSON cannot name it |
| Invalid provenance file at the start | Its entries are ignored and the report says so. At the end of the range it is exit code 2. |

Limits: 50,000 commits, 5,000 versions of the provenance file, 8 MiB for one version and 256 MiB for one answer of Git.

## Reports

Names are printed with control characters as codes, and a path that looks like a secret is hidden. `##` and `::` have a code too, because
GitHub and Azure Pipelines run commands from the log. Commit messages are never printed.
The text lists 200 files. The JSON report has all of them.

```json
{
  "schemaVersion": 1,
  "base": "4ea1fd1e04142132e29a54c2d76ab5562cd829a1",
  "head": "3f1c0f7c1e6f3f5f0a5a2f6f0e8c1f0d9b7a6c55",
  "passed": false,
  "commits": 2,
  "agentCommits": 1,
  "files": [
    {
      "path": "Orders/Main.xaml",
      "kind": "file",
      "sha256": "a163cb2c44e87ff070faaf632c08dba417cec672f7f06c628674eef138d3ff90",
      "review": "otherContent",
      "agent": "claude-code",
      "commit": "3f1c0f7c1e6f3f5f0a5a2f6f0e8c1f0d9b7a6c55"
    }
  ],
  "deleted": [],
  "baseIgnored": false
}
```

`review` is `reviewed`, `missing`, `otherContent`, `agentReviewer` or `agentCommit`. `commit` is `null` if only an entry names the agent.
New properties can follow in version 1.

## What it cannot do

- See an agent that nobody named. A missing trailer looks like a person.
- Tell who really made a commit. Names and addresses in Git are free text. Signed commits and branch rules are separate controls.
- Tell whether the reviewer read or understood the file.
- Protect itself. Somebody who can change the pipeline or the pinned tool can remove the check. The [hardening guide](agent-hardening.md) says how to limit that.

The provenance file has no signature.
