# See one job as a trace

[Main.xaml](Main.xaml) is a Visual Basic entry workflow without external systems. Two steps run in
parallel and one of them fails. A Catch handles the failure, so the job succeeds.

## Run it

1. Start an [OpenTelemetry Collector](https://opentelemetry.io/docs/collector/quick-start/) on your
   computer. The official image prints every span that it receives.

   ```sh
   docker run --rm -p 127.0.0.1:4318:4318 otel/opentelemetry-collector:0.167.0
   ```

2. Create a test process in Studio with Visual Basic expressions. Install
   `M.Super.OpenTelemetry.Activities` and use **Main.xaml** as the entry point.
3. Open **Project Settings → OpenTelemetry**. Set **Endpoint** to `http://127.0.0.1:4318`.
4. Run the process once. Look for `OpenTelemetry` in `sinks` on the Robot's startup line and for
   the spans in the collector's output.

## Read the trace

Indentation shows the parent of each span. The first line is the job.

```text
Process name
  Main
    Attach monitoring
    Prepare the import
      Wait for the portal
      Read the price
        Call the price service (Error)
        Use the standard price
    Save the invoice
```

- **Call the price service** has the status Error and an `exception` event with the type
  `System.TimeoutException`. The other spans have no status, because the Catch handled the failure.
- **Prepare the import** takes about one second. Its two children start together.
- The sequence **Import invoices** has no span. The [default volume policy](../../docs/volume-control.md)
  leaves out nested sequences, and their steps move up one level.

Now remove the Catch and run the process again. The job fails, and every span from
**Call the price service** up to the job has the status Error.

The [test](../../tests/Super.OpenTelemetry.Activities.Tests/SampleTests.cs) runs this workflow without
a Robot and compares the result with the tree above. A run in Studio is not verified yet.
See the [guide](../../docs/opentelemetry.md) for settings, headers and limits.
