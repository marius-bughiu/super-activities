Use these activities when jobs on different robots share something that only one or a few of
them may use at a time. A server that you already run decides who enters. Choose SQL Server,
Redis or an Azure Blob container. The package works in Windows and cross-platform projects
without Super Initialize. Verification on a live Robot and in Studio is pending.

## Choose an activity

- [Lock Scope](activities/LockScope.md) runs steps in one job at a time.
- [Semaphore Scope](activities/SemaphoreScope.md) runs steps in a limited number of jobs.
- [Ensure Single Instance](activities/EnsureSingleInstance.md) skips, delays or fails a job
  while another job of the same process runs.
- [Acquire Lock](activities/AcquireLock.md) and [Release Lock](activities/ReleaseLock.md)
  keep a lock across steps that do not fit in one scope.

## Connect to a server

Read **Connection string** from an Orchestrator Credential asset with **Get Credential** and
bind the `SecureString` password. Keep it out of the project. All jobs that compete need the
same server.

For SQL Server the string must name a database, the same one for all jobs. Your project needs
the package `Microsoft.Data.SqlClient`.
`UiPath.Database.Activities` brings it along. Otherwise add version 6.1, or 5.2 if the project
targets .NET 6. For Azure Blob supply the URL of a container with a SAS token that has
**Write** permission.

## Handle errors

| Exception in `Super.Coordination.Activities` | Meaning |
| --- | --- |
| `LockNotAcquiredException` | Other jobs kept the resource for the whole **Wait timeout**. The body did not run. |
| `LeaseLostException` | The job lost its lock while the body ran. Another job may have entered. Finished steps are not undone. |
| `CoordinationStoreException` | The server was not reachable or refused the request. The message has an error code without host or login names. |

The body's own exception always reaches **Try Catch** unchanged. The
[online guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/coordination.md)
explains server setup, limits, telemetry and common errors.
