# Follow a job into an isolated workflow

Two Visual Basic workflows without external systems. [Main.xaml](Main.xaml) attaches Super and reads its
trace context. [Child.xaml](Child.xaml) has no **Super Initialize**. It attaches by itself because it contains
**Super Scope** and receives the context in the argument `in_TraceParent`. This is for a file that another workflow
invokes. To publish the child as its own process, place Super Initialize first, because the analyzer rule SUPER-001
requires it in every entry point.

## Run it

1. Start a collector and set the endpoint as in the [first trace sample](../opentelemetry/README.md).
2. Create a test process with Visual Basic expressions and install `M.Super.OpenTelemetry.Activities`. Add
   both files.
3. In **Main.xaml**, replace the last step with **Invoke Workflow File**. Select `Child.xaml`, turn on
   **Isolated** and pass `TraceParent` to `in_TraceParent`.
4. Run **Main.xaml**.

## Read the trace

```text
Invoices
  Main
    Attach monitoring
    Read the trace context
    Replace with Invoke Workflow File
  Invoices, isolated
    Child
      Check the invoice
        Read the totals
        Compare with the order
```

The names **Invoices** and **Invoices, isolated** stand for the two job spans. Both have the name of your
process. The second one is a child of the first, because the caller passed the job span on.

If you clear the argument, the child still runs but sends nothing. Read
[Attach without Super Initialize](../../docs/workflow-attachment.md#attach-without-super-initialize) for the
rules and for the setting that turns this off.

A [test](../../tests/Super.OpenTelemetry.Activities.Tests/TraceContextTests.cs) runs both workflows without a
Robot, hands the argument over as JSON and compares the trace with the tree above. Another one runs a child
workflow in a separate process. Runs with **Invoke Workflow File** on a Robot are
[not verified yet](../../docs/robot-compatibility.md#coverage-across-executors).
