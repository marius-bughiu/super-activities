Use these activities when jobs on different robots share something that only one or a few of
them may use at a time, when a retried job must not repeat a side effect, or when many robots call one system. A server that you already
run decides who enters. Choose SQL Server, PostgreSQL, Redis or an Azure Blob container. The package works in Windows and cross-platform projects
without Super Initialize. Verification on a live Robot and in Studio is pending.

## Choose an activity

- [Lock Scope](activities/LockScope.md) runs steps in one job at a time.
- [Semaphore Scope](activities/SemaphoreScope.md) runs steps in a limited number of jobs.
- [Ensure Single Instance](activities/EnsureSingleInstance.md) skips, delays or fails a job
  while another job of the same process runs.
- [Acquire Lock](activities/AcquireLock.md) and [Release Lock](activities/ReleaseLock.md)
  keep a lock across steps that do not fit in one scope.
- [Run Once](activities/RunOnce.md) skips its body when a job has already finished the step with
  the same key.
- [Was Step Done](activities/WasStepDone.md), [Mark Step Done](activities/MarkStepDone.md) and
  [Clear Idempotency Key](activities/ClearIdempotencyKey.md) read or change the record of a step.
- [Rate Limit Scope](activities/RateLimitScope.md) starts its body only as often as a limit for all jobs allows.
- [Circuit Breaker Scope](activities/CircuitBreakerScope.md) stops calls to a system that failed several times in any job.
- [Get Circuit State](activities/GetCircuitState.md) and [Reset Circuit](activities/ResetCircuit.md) read
  or close a circuit.

## Connect to a server

Read **Connection string** from an Orchestrator Credential asset with **Get Credential** and
bind the `SecureString` password. Keep it out of the project. All jobs that compete need the
same server.

For SQL Server the string must name a database, the same one for all jobs. Your project needs
the package `Microsoft.Data.SqlClient`.
`UiPath.Database.Activities` brings it along. Otherwise add version 6.1, or 5.2 if the project
targets .NET 6. For Azure Blob supply the URL of a container with a SAS token that has
**Write** permission. It cannot keep finished steps, rate limits or circuits.

PostgreSQL needs the package `Npgsql` 8.0 in your project, a database name in the string and a table.
Steps, rate limits and circuits need this table in SQL Server too. An administrator
creates it with `postgresql.sql` or `sqlserver.sql` from the folder `content/schema` of this package. The
[online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-once.md#prepare-the-server)
explains the role and the cleanup.

## Handle errors

| Exception in `Super.Coordination.Activities` | Meaning |
| --- | --- |
| `LockNotAcquiredException` | Other jobs kept the resource for the whole **Wait timeout**. The body did not run. |
| `StepInProgressException` | Another job is working on the step and did not finish within **Wait timeout**. |
| `StepOutputException` | An output of a step cannot be stored or read. The step itself counts as done. |
| `RateLimitExceededException` | No permit becomes free within **Wait timeout**. `RetryAfter` tells when the next one is free. The body did not run. |
| `CircuitOpenException` | The called system failed before, so the body did not run. `RetryAfter` tells when a new attempt makes sense. |
| `LeaseLostException` | The job lost its lock while the body ran. Another job may have entered. Finished steps are not undone. |
| `CoordinationStoreException` | The server was not reachable or refused the request. The message has an error code without host or login names. |

The body's own exception always reaches **Try Catch** unchanged. The
[online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/coordination.md)
explains server setup, limits, telemetry and common errors.
