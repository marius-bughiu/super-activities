# Follow a queue item from the dispatcher to the performer

Two Visual Basic workflows without external systems. [Dispatch.xaml](Dispatch.xaml) creates the content of
one queue item and adds its trace context. [Perform.xaml](Perform.xaml) receives the content and links its
work to the dispatcher.

## Run it

1. Start a collector and set the endpoint as in the [first trace sample](../opentelemetry/README.md).
2. Create one test process for each workflow with Visual Basic expressions. Install
   `M.Super.OpenTelemetry.Activities` in both.
3. Run **Dispatch.xaml**. Its output argument `SpecificContent` now has the entries `InvoiceNumber` and
   `traceparent`.
4. Run **Perform.xaml** with this content as the input argument `SpecificContent`.

## Read the two traces

```text
Dispatcher
  Dispatch
    Attach monitoring
    Describe the invoice
    Add the trace context
    Replace with Add Queue Item
```

```text
Performer
  Perform
    Attach monitoring
    Replace with Get Transaction Item
    Report the result
      process Invoices
        Link to the dispatcher
        Post the invoice
```

The names **Dispatcher** and **Performer** stand for your process names. The span **process Invoices** is the
Sequence **Process the invoice**. It has a link to the job span **Dispatcher**. Each job keeps its own trace.

Let the performer fail by adding a **Throw** after **Post the invoice**. The Catch handles the exception and
the job succeeds. Only **process Invoices** and the failed step have the status Error.

## Use real queues

- In the dispatcher, replace the last step with **Add Queue Item** and pass the dictionary as its item
  collection.
- In the performer, use **Get Transaction Item** and set **Specific content** to
  `TransactionItem.SpecificContent`. Set the transaction status in the Try and in the Catch.

The [test](../../tests/Super.OpenTelemetry.Activities.Tests/TraceContextTests.cs) runs both workflows without a
Robot, stores the item as JSON between them and compares the traces with the trees above. Runs with an
Orchestrator queue are not verified yet. See the [guide](../../docs/trace-context.md).
