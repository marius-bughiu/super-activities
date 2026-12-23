# Retry With Backoff on a test Robot

Follow the [project generation steps](../../../docs/robot-compatibility.md#reproduce-the-cli-checks)
on Windows with `--platform Windows` and on Linux or macOS with `--platform Portable`.
Use separate output folders. For a .NET 8 target, open `SuperRetryWindows8` and
`SuperRetryPortable8` in Studio with the local feed enabled. Each uses the same
[VB workflow](Main.xaml) and only one direct dependency, `M.Super.Activities`.
CI restores, analyzes and packs the projects. Run the following checks separately
on licensed test Robots with access to that package version. Before a release, run the
[Poll Until](../poll/README.md) and [validation](../validate/README.md) checks for the
same package as well.

## Normal run

1. In Studio, verify the two scopes, their action containers, the Boolean condition,
   the strategy dropdown and the two output bindings after saving and reopening.
2. Run without debugger pauses. Check for `Exponential attempt 1` through
   `Exponential attempt 6`. Measure successive timestamps against the intended
   waits of 1, 2, 4, 8 and 10 seconds. Record the observed differences and any
   scheduling overhead. The first retry warning should report an exception and
   the next four should report a false condition.
3. Expect one more retry warning for the second scope with a 100 ms delay,
   followed by `Retry checks passed`. The workflow checks both attempt counts,
   five cleanup calls, the first exception returned after recovery and the identity
   and nonempty stack trace of the final `InvalidOperationException`.
   In Debug, inspect `failure.StackTrace` in the typed catch for the original
   Throw activity frame.

## Graceful Orchestrator stop

[Orchestrator Stop](https://docs.uipath.com/orchestrator/standalone/2026.10/user-guide/managing-jobs)
signals a request. The workflow must observe it. Use a copy of the project, add
UiPath.System.Activities and replace Main.xaml with [OrchestratorStop.xaml](OrchestratorStop.xaml).
The Portable example compiled with System 24.10.11 on .NET 8 and 26.10.2 on .NET 10.
Each build included UiPath.System.Activities.Runtime in its process dependencies.

Run on a connected test Robot. After the first retry warning, request **Stop**
during the 30 second delay. The second branch polls
[Should Stop](https://docs.uipath.com/activities/other/latest/workflow/should-stop)
once a second. When it sees the request, Parallel's completion condition cancels
the retry branch. Expect `Final attempt count 1` and no second attempt. Repeat
without requesting Stop and expect `Final attempt count 2`. Forced termination
can bypass cleanup, so keep it separate from this check.

## Failure paths

Use a fresh copy for each change. Keep **Continue on error** off.

| Test | Change to the first scope | Expected result |
| --- | --- | --- |
| Exclusion | Set **Never retry on** to `System.InvalidOperationException`, leaving **Retry on** unchanged. | Attempt one propagates the original transient failure without a retry. |
| Deadline | Set **Initial delay** to 6 s and **Deadline** to 5 s. | Attempt one propagates the original transient failure before cleanup or a retry wait. |
| Business exception | In the copy only, add a compatible `UiPath.System.Activities` package. Clear **Retry on**, change the type of `transientError` to `System.Exception` and its default to `New UiPath.Core.BusinessRuleException("synthetic business")`. | With **Stop on business exception** enabled the first attempt propagates that exception. With it disabled the normal checks pass. |

Record the project target, OS, Studio and Robot builds, package versions, log counts,
timings and outcomes for [#73](https://github.com/marius-bughiu/super-activities/issues/73).
Keep raw logs and stack traces in the test environment.
