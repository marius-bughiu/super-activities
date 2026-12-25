# Review a workflow change

Two versions of a small synthetic project, and what [`super diff`](../../docs/diff.md) and
[`super digest`](../../docs/digest.md) print for them. No Studio is needed.

```sh
super diff before after --format markdown
super digest after
```

| File | Content |
| --- | --- |
| [before](before) and [after](after) | The project with two workflows and an Object Repository. |
| [report.md](report.md) | The Markdown report. GitHub shows it as in a pull request comment. |
| [digest.txt](digest.txt) | The outline of the new version. |

Compare the report with `git diff --no-index before after`. In the new version an argument has a new name, the tax rate is
an argument, a check for large amounts was added and a log message moved to the end. `Workflows/PostInvoice.xaml`
only has other sizes, so the report counts it in its last line.

The Object Repository imitates the files of Studio, whose format UiPath does not document. No Studio has opened
this project.
