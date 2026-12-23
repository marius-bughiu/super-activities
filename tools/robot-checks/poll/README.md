# Poll Until on a test Robot

Follow the [project generation steps](../../../docs/robot-compatibility.md#reproduce-the-cli-checks)
on Windows with `--platform Windows` and on Linux or macOS with `--platform Portable`.
Use separate output folders. For a .NET 8 target, open `SuperPollWindows8` and
`SuperPollPortable8` in Studio with the local feed enabled. Each uses the same
[VB workflow](Main.xaml) and only one direct dependency, `M.Super.Activities`.
CI restores, analyzes and packs the projects. Run the following checks separately
on licensed test Robots with access to that package version.

## Studio designer

Poll Until is a generic activity with a generic designer. Run these steps in each
Studio version that you support.

1. Drag **Poll Until** from **Building Blocks** into a new workflow. It should start
   with the type `String`. Record where Studio lets you change the type.
2. Set the type to `Int32`. Enter an integer expression in **Value** and bind
   **Result** to an `Int32` variable. Enter text in **Value** and expect a validation
   error. Record which fields keep their content after a type change.
3. Open the generated Main.xaml. Check the body container, **Value**, **Condition**,
   the strategy dropdown and the output bindings of both scopes. Save, reopen and
   compare them.

## Normal run

1. Run without debugger pauses. Expect `Poll check 1` to `Poll check 3` with waits of
   1 and 2 seconds.
2. Expect `Timeout check 1` to `Timeout check 3` with waits of 2 seconds. One second
   later expect this line and no fourth check.

   ```text
   Poll Until reached its timeout of 00:00:05 without meeting the condition. Attempts: 3. Last value: 3.
   ```

3. Expect `Poll checks passed`. The workflow itself compares the values, attempts,
   elapsed times and **Timed out**. It accepts a first scope that ends 0.1 seconds
   early, because timers are not exact.
4. Repeat with the Robot log level **Verbose**. Expect five lines that begin with
   `[Super.Activities] Poll Until is not ready after attempt`. Only the second line
   gives an exception as the reason. At the level Information, expect none.

## Graceful Orchestrator stop

Use a copy of the project, add UiPath.System.Activities and replace Main.xaml with
[OrchestratorStop.xaml](OrchestratorStop.xaml). The [retry guide](../retry/README.md#graceful-orchestrator-stop)
explains how the second branch reads the request.

Run on a connected test Robot. After `Stop check 1`, request **Stop** during the 30
second wait. Expect `Final check count 1` and no second check. Repeat without
requesting Stop and expect `Final check count 2`.

## Failure paths

Use a fresh copy for each change.

| Test | Change | Expected result |
| --- | --- | --- |
| Unlisted error | Clear **Not ready on** in the first scope. | The second check propagates the original error. No third check runs. |
| Business exception | In the copy only, add a compatible `UiPath.System.Activities` package. Set **Not ready on** in the first scope to `System.Exception`. Change the type of `notReady` to `System.Exception` and its default to `New UiPath.Core.BusinessRuleException("synthetic business")`. | The second check propagates that exception. No third check runs. |
| Suppressed timeout | Turn **Throw on timeout** off in the second scope. | An empty line replaces the timeout message. The run still ends with `Poll checks passed`. |

## Samples

Run the [file sample](../../../samples/poll-file/README.md) with a file that grows during
the wait. Run the [job sample](../../../samples/poll-api-job/README.md) against a test
endpoint. Stop that endpoint for one check and delay another answer for more than 10
seconds. The wait should continue both times.

Record the project target, OS, Studio and Robot builds, package versions, log counts,
timings and outcomes for [#101](https://github.com/marius-bughiu/super-activities/issues/101).
Keep raw logs and stack traces in the test environment.
