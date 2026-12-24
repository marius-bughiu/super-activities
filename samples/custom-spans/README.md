# Add your own spans to a trace

[Main.xaml](Main.xaml) is a Visual Basic entry workflow without external systems. It wraps the work on one
invoice in **Start Span**, records a handled exception and adds business values to the trace.

## Run it

1. Create a test process in Studio with Visual Basic expressions. Install
   `M.Super.OpenTelemetry.Activities` and use **Main.xaml** as the entry point.
2. Start a collector and set its address, as in the [first sample](../opentelemetry/README.md#run-it).
3. Run the process once and look at the spans in the collector's output.

## Read the trace

Indentation shows the parent of each span. The first line is the job.

```text
Process name
  Main
    Attach monitoring
    Process invoice
      Look up supplier (Error)
        Try the service
          Call the service (Error)
      Save the invoice
```

- **Process invoice** has the attributes `invoice.id`, `invoice.amount` and `invoice.approved`. The amount
  is a number. The last one comes from **Add Span Attributes** inside the span.
- **Look up supplier** has the kind Client. **Record Exception** gave it an `exception` event and, because
  **Set error status** is on, the status Error. The event `Local list used` follows with
  `supplier.list.age_days`.
- **Call the service** has an `exception` event of its own. Super adds that one without your help,
  because the exception started there.
- The job has `invoices.processed`, because the **Target** of that step is **Root**. The job succeeds.
- **Record Exception**, **Add Span Event** and **Add Span Attributes** have no spans.

## Use Application Insights instead

Install `M.Super.AppInsights.Activities` too and set its [connection string](../../docs/app-insights-connection.md).
Set **Project Settings → OpenTelemetry → Enabled** to **False** if you have no collector. The spans are
then dependencies, both exceptions are in `exceptions` and `Local list used` is in `customEvents`. See the
[queries](../../docs/custom-spans.md#application-insights).

The [tests](../../tests/Super.OpenTelemetry.Activities.Tests/CustomSpanSampleTests.cs) run the workflow without a
Robot and compare the result with the tree above. The
[Application Insights tests](../../tests/Super.AppInsights.Activities.Tests/CustomSpanTests.cs) do the same for that
destination. A run in Studio is not verified yet.
