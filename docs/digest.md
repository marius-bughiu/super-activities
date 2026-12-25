# Outline a workflow

`super digest` prints a compact outline of one workflow or of a project with all its workflows. A coding agent or a
reviewer can read it instead of the XAML.

The command is part of the unreleased [Super CLI](cli.md). It runs offline on Windows, Linux and macOS without
Studio and reads files as text, like [`super diff`](diff.md).

```sh
super digest ./Orders
super digest ./Orders/Main.xaml --max-size 8000
```

```text
Main.xaml: 6 activities
 in in_InvoiceNumber String
 in in_NetAmount Decimal
 invokes Workflows\PostInvoice.xaml
 Sequence "Post an invoice" @20
  var total Decimal
  Assign "Calculate total" @29 To=[total] Value=[in_NetAmount * (1D + in_TaxRate)]
  If "Ask for approval above the limit" @37 Condition=[total > 10000D]
   Then: LogMessage "Log approval" @39 Level=Warn Message=["Invoice " & in_InvoiceNumber & " needs an approval."]
```

One line stands for one activity. The number behind `@` is its line in the file. Expressions are in brackets. `->` is
a connection of a flowchart or a state machine, or a link to another activity. A project starts with its settings and
dependencies, then its main workflow and the other entry points. The [sample](../samples/workflow-review/README.md)
shows a complete outline.

Layout, `IdRef` values, namespaces and values that are not set are missing. A value ends after 120 characters. Use the
line number to read the file for more.

## Size

The outline has at most 32,000 UTF-8 bytes. `--max-size` sets another limit, at least 4000. If the
outline is too long, the command leaves out

1. all property values,
2. then the innermost activities, level by level,
3. then the last files.

The last line names what is missing, for example
`Left out: property values, 30 activities below level 5. Use one file or a higher --max-size.`

A synthetic [state machine](../tests/Super.Cli.Tests/Data/Review/Framework.xaml) in the shape of the UiPath REFramework has 66,526
bytes of XAML with 74 activities. Its complete outline has 7,506 bytes. **The budget for it is 9,000 bytes**, and a
[test](../tests/Super.Cli.Tests/Review/DigestTests.cs) fails above it. The file is not a copy of the UiPath
template.

## Untrusted text and secrets

A value that looks like a secret is replaced with `(hidden: password)` or another kind, as in
[`super diff`](diff.md#untrusted-content-and-secrets). Line breaks and control characters appear as codes, so a
workflow cannot add a line. **Display names and annotations are still text from the author of the workflow.** Give an
agent the outline as data, never as instructions.

| Exit code | Meaning |
| --- | --- |
| 0 | The outline is complete, or its last line names what is missing. |
| 2 | Invalid input or a failure. |
| 3 | At least one file could not be read. The outline names it. |
