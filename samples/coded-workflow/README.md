# Monitor a coded workflow

A C# workflow that posts a list of amounts. It reports its steps, one business event and its outcome
to every Super extension of the project.

- [SuperAdapter.cs](SuperAdapter.cs) starts and completes the run. Every coded workflow in the project uses it.
- [PostInvoices.cs](PostInvoices.cs) is the workflow, with a scope, nested steps and an event.

## Run it

1. Create a **Cross-platform** or **Windows** process in Studio. Install `M.Super.AppInsights.Activities`
   and set its connection string, or install another package with a Super extension.
2. Add a coded workflow named `PostInvoices` and a code file named `SuperAdapter`. Replace their content with the two files.
3. In both files replace the namespace `InvoiceProcess` with the one that Studio wrote.
4. Run **PostInvoices.cs** with `amounts` set to `{ "10.5", "abc", "2" }`. It returns `12.5`.
5. Look for `path=Code` and `status=Attached` on the startup line in the Robot log.

## What it reports

```text
PostInvoices.cs
  Post invoices
    Post invoice
      Read the amount
    Post invoice
      Read the amount (Faulted, handled)
    Post invoice
      Read the amount
  Check the result
```

The event `InvoicesPosted` has the properties `Total` and `Rejected`. In Application Insights the run is a
[request](../../docs/app-insights-transactions.md), each step a dependency and the event a custom event.

Run it again with `{ "abc" }`. **Check the result** throws, the workflow fails with the same exception and
the run ends as Faulted.

The [tests](../../tests/Super.Extensions.Tests/CodedWorkflowTests.cs) compile these files against
`UiPath.CodedWorkflows` 24.10.0 and 26.10.0 and run them without a Robot. A run in Studio is not
verified yet. The sample has no `project.json`, because none has been checked in Studio.
See the [guide](../../docs/coded-workflows.md) for the API and its limits.
