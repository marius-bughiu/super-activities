# Design note: a merge driver for XAML

**Decision: no-go.** Super does not ship a Git merge driver for workflows. Use [`super diff`](diff.md) to see both sides and
resolve conflicts in Studio.

## The idea

Git can hand a conflicted file to a program. [.gitattributes](https://git-scm.com/docs/gitattributes) would
name `merge=super-xaml` for `*.xaml`, and `super merge %O %A %B` would match the activities of both sides against the
common version with the matching of `super diff`. Edits of different activities would merge without a conflict.

## Why not

- **It would not run where most merges happen.** A driver is defined in the Git configuration of each clone, never in the
  repository. GitLab.com [does not support](https://docs.gitlab.com/user/project/repository/files/git_attributes) custom
  drivers. For GitHub there is no documentation of support, and users report that it
  [ignores even the built-in `union` driver](https://github.com/orgs/community/discussions/9288). The pull request would still show the conflict.
- **A clean merge can be a wrong workflow.** One side renames a variable and the other one uses the old name in a
  new activity. Text and tree merge without a conflict, and the workflow fails when it is compiled or, worse, reads
  another value. A person who sees a conflict looks at it.
- **The file must be written, not only read.** `super diff` can ignore an unknown element. A driver must keep every byte of it,
  including view state, `x:Reference` labels, `IdRef` values that both sides assigned, and the debug symbols. A mistake breaks
  the file in Studio, and only Studio can prove the opposite.
- **Studio already has a tool.** Its [Solve conflicts](https://docs.uipath.com/studio/standalone/2026.10/user-guide/solving-conflicts)
  window shows both versions of a workflow and takes one side for each section.

## What would change the decision

All of these together:

1. A hosted Git service runs drivers, or teams ask for a tool that they start by hand after a conflict.
2. The driver stops for a person whenever both sides touch the same container, or one side changes the name or type of
   something that the other side uses.
3. Merged files from a corpus of real projects open, validate and compile in each supported Studio.

The first step would then be `super merge --check`. It only reports which conflicts are independent and writes nothing.
The [tree model](../src/Super.Cli/Xaml) and the matching can stay as they are.
