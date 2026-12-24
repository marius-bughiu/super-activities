# Workflow comparison in a pull request

The composite action runs [`super diff`](../../../docs/diff.md) and keeps **one** comment on the pull request up to
date. It needs no Studio and no secret, runs no code of the pull request and changes no other comment.

Use a Linux runner. Install the .NET 10 runtime and an exact `M.Super.Cli` version that includes `super diff`. For
the unreleased command, follow the [local tool instructions](../../../docs/cli.md#try-one-project). Replace the
placeholder below with a reviewed commit SHA.

```yaml
on:
  pull_request:
    paths: ['**/*.xaml', '**/project.json', '**/.objects/**']

permissions:
  contents: read
  pull-requests: write

# Two runs at the same time could both add a comment.
concurrency:
  group: super-diff-${{ github.event.pull_request.number }}
  cancel-in-progress: true

jobs:
  compare:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          fetch-depth: 2
          persist-credentials: false
      # Install the super tool here and add it to PATH.
      - uses: marius-bughiu/super-activities/.github/actions/super-diff@<commit-sha>
```

For a pull request GitHub checks out [a merge commit](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#pull_request).
Its first parent is the target branch, so the defaults compare exactly what the pull request changes.
`fetch-depth: 2` fetches both. Without the merge commit the action stops and asks for `base` and `head`.

| Input | Default | Meaning |
| --- | --- | --- |
| `base`, `head` | `HEAD^1`, `HEAD` | Versions as [`super diff` takes them](../../../docs/diff.md#run-it), for example `origin/main:Orders`. |
| `key` | `workflows` | Name of the comment. Use a different one for each step that writes to the same pull request. |
| `comment` | `true` | `false` writes only to the job summary. |
| `author` | `github-actions[bot]` | Login that owns `token`. Set both if you use a GitHub App. |
| `token` | The token of the job | Needs `pull-requests: write`. |

The outputs are `changes`, which is `true` or `false`, and `report`, the path of the Markdown file.

## What it does

- It finds its comment by a hidden marker in the first line **and** by the author. Somebody else can copy the marker, but
  the action never edits that comment.
- Without any change it adds no comment. An older comment is updated to say so.
- If a file cannot be compared, the job passes with a warning, and the report names the file.
- **Pull requests from forks and from Dependabot** get a token that cannot write. The report then goes to the
  [job summary](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-commands#adding-a-job-summary),
  as in every other case without a comment.
- `pull_request_target` is refused. That event gives a fork's pull request a token with write access.
- A comment can have 65,536 characters. GitHub does not document this limit, but its API names it when it refuses a longer one. The report has at
  most 60,000 bytes and ends with the number of missing changes.

The log never contains the report. Text of the workflow is escaped, and values that look like a secret are hidden.
See [untrusted content](../../../docs/diff.md#untrusted-content-and-secrets).

[test-action.sh](../../../tools/diff/test-action.sh) runs the script with stand-ins for `super` and the GitHub CLI. The
[workflow](../../workflows/diff.yml) runs the action with the packed tool on Ubuntu without a comment. A comment on a real pull
request is [not verified](../../../docs/robot-compatibility.md#verify-the-workflow-comparison).
