# Read what a run did

[Main.xaml](Main.xaml) is a Visual Basic entry workflow without external systems. Two steps wait in
parallel and one step fails. A Catch handles the failure. At the end the workflow reads its own
[run summary](../../docs/run-summary.md) and writes it to the output.

## Run it

1. Create a test process in Studio with Visual Basic expressions. Install
   `M.Super.Diagnostics.Activities` and use **Main.xaml** as the entry point.
2. Run the process once and find the JSON document in the output.

## Read the document

- `partial` is `true`, because the workflow still runs when it reads the summary.
- `slowest` lists **Wait for the portal** before **Wait for the price list**. They overlap and
  both count in full. The Parallel around them is a container and is not listed. **Attach monitoring** loads
  Super and can take longer than both.
- `exceptions.groups` has one entry with the type `System.TimeoutException` and the activity
  **Call the price service**. `handled` is 1.
- `activities.faulted` is 1.

Set `SUPER_DISABLED=true` in the environment of the Robot and run it again. The workflow takes the
other branch, because **Available** is `False`.

With an installed sink, such as `M.Super.AppInsights.Activities`, the final summary also arrives there
when the process ends. It has the last steps too, and `partial` is `false`.

The [tests](../../tests/Super.Diagnostics.Activities.Tests/RunSummarySampleTests.cs) run both cases
without a Robot. A run in Studio is not verified yet.
