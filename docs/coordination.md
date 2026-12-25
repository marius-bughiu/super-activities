# Locks between robots

Use [M.Super.Coordination.Activities](../src/Super.Coordination.Activities/README.md) when jobs
on different robots share something that only one or a few of them may use at a time. Examples
are a ledger file, an account in a target application and a license with two seats.
The activities work in Windows and cross-platform projects without Super Initialize. The same
package has [Run Once](run-once.md), which keeps a retried job from repeating a side effect, and
[rate limits and circuit breakers](resilience.md) for calls to a shared system.

| Activity | Use it to |
| --- | --- |
| **Lock Scope** | Run steps in one job at a time. |
| **Semaphore Scope** | Run steps in a limited number of jobs at a time. |
| **Ensure Single Instance** | Skip, delay or fail a job while another job of the same process runs. |
| **Acquire Lock** and **Release Lock** | Keep a lock across steps that do not fit in one scope. |

A server that you already run decides who enters. The
[backend tests](../tests/Super.Coordination.Activities.Tests/BackendTests.cs) start several
processes against SQL Server, PostgreSQL, Redis, Valkey and an Azure Storage emulator. Runs on a licensed
Robot are [still open](robot-compatibility.md#check-the-coordination-activities).

## Choose a server

All jobs that compete must use the same server. Choose one that every robot can reach reliably.
While it is down no job can enter, and running scopes lose their lock. No provider rules out that
two jobs are inside for a short time after the server fails. Therefore also
[protect writes that must not happen twice](#a-job-can-lose-its-lock) in the target system.

| Provider | Connection string | Requirements |
| --- | --- | --- |
| **SQL Server** | [Microsoft.Data.SqlClient format](https://learn.microsoft.com/en-us/dotnet/api/microsoft.data.sqlclient.sqlconnection.connectionstring) | The string names a database, the same one for all jobs. The login can open it. |
| **PostgreSQL** | [Npgsql format](https://www.npgsql.org/doc/connection-string-parameters.html) | A [table](#postgresql) in a database that the string names, the same one for all jobs. |
| **Redis** | [StackExchange.Redis format](https://github.com/StackExchange/StackExchange.Redis/blob/2.7.33/docs/Configuration.md) | Redis 5 or later, or Valkey. The tests use Redis 7.2 and Valkey 8.1. |
| **Azure Blob** | SAS URL of a blob container | Write permission on that container and HTTPS access from the robots. |

### SQL Server

The activities use [application locks](https://learn.microsoft.com/en-us/sql/relational-databases/system-stored-procedures/sp-getapplock-transact-sql).
They create no table and need no further permission. Each scope keeps one connection open.

A restart or a failover [frees every lock](https://learn.microsoft.com/en-us/sql/relational-databases/system-stored-procedures/sp-getapplock-transact-sql#remarks).
Another job can then enter before the first one notices. The first one notices within 3 seconds
if the server closed the connection, and within 13.5 seconds if it only stopped answering.

Replicas do not share their locks. The activities therefore ask for the primary replica, even
if the connection string says `ApplicationIntent=ReadOnly`.

Your project supplies the driver. `UiPath.Database.Activities` brings it along. Without that
package add `Microsoft.Data.SqlClient` 6.1, or 5.2 if the project targets .NET 6. Microsoft
[no longer supports 5.2](https://learn.microsoft.com/en-us/sql/connect/ado-net/sqlclient-driver-support-lifecycle).
No activity in Studio belongs to the driver, so check that it is still among the dependencies
after you remove unused packages.

On Windows the driver also needs the native library `Microsoft.Data.SqlClient.SNI.dll`. NuGet restores it with the
driver in a package of its own, `Microsoft.Data.SqlClient.SNI.runtime`. A workflow host loads activities from the
package folder and may not find native files there. Super then looks in that package itself.

### PostgreSQL

An administrator creates the table `super.coordination` once with a
[script from the package](run-once.md#prepare-the-server). A lock is a row that ends after
**Lease duration**. It survives a new connection, a restart of the server and a connection pooler.
We do not use advisory locks, because they
[belong to the session](https://www.postgresql.org/docs/current/explicit-locking.html#ADVISORY-LOCKS)
and [PgBouncer cannot keep them](https://www.pgbouncer.org/features.html) in its transaction mode.

With asynchronous replication a standby that takes over may not know the newest row, and two jobs
can enter. Always connect to the primary server.

Add the package `Npgsql` to your project. Version 8.0 has assemblies for .NET 6 and .NET 8. Our tests run
versions 8.0 and 10.0. Npgsql encrypts the connection [only if the server offers it](https://www.npgsql.org/doc/security.html).
Add `SSL Mode=VerifyFull` to require encryption and check the certificate.

### Redis or Valkey

Use a server with the [eviction policy](https://redis.io/docs/latest/develop/reference/eviction/)
`noeviction`. With any other policy a full server can delete a lock. Azure Cache for Redis
[starts with `volatile-lru`](https://learn.microsoft.com/en-us/azure/azure-cache-for-redis/cache-configure).

Redis copies changes to replicas with a delay. A replica that takes over after a failure may
not know the newest lock, and two jobs can enter. The same can happen after a restart that
lost data. [Redis describes both cases](https://redis.io/docs/latest/develop/clients/patterns/distributed-locks/).
SQL Server deletes no lock to save memory, but a restart or failover frees its locks as well.

Another server with the Redis protocol must run each script as one step, as Redis and Valkey do.
Garnet needs the option `--lua-transaction-mode` for that. Without it our test let several jobs
in at once.

### Azure Blob

1. Create a container that you use only for locks.
2. Create a [shared access signature](https://learn.microsoft.com/en-us/azure/storage/common/storage-sas-overview)
   for this container with **Write** as its only permission. Microsoft recommends a user
   delegation SAS, which lasts at most seven days. For a longer time use a service SAS with
   a stored access policy.
3. Let it expire later than the longest job ends. A job whose token expires loses its lock.

The container keeps one empty blob per resource name, and a semaphore has one per holder.
Each waiting job sends a request every one to two seconds, for a semaphore up to one per holder.

## Protect a step

1. Install **M.Super.Coordination.Activities**.
2. Save the connection string as the password of an Orchestrator
   [Credential asset](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-assets).
   Keep it out of Project Settings, argument defaults and the XAML, because these are part of
   the published package.
3. Read the asset with **Get Credential** and bind its password output to a `SecureString`
   variable.
4. Add **Lock Scope**. Set **Resource** to a name that all competing jobs share, such as
   `finance/ledger`. Select **Provider** and bind **Connection string** to the variable.
5. Move the steps that use the shared resource into **Body**. Leave slow preparation outside,
   because other jobs wait until the body ends.
6. **Wait timeout** is five minutes by default. When other jobs keep the resource for that
   long, the scope throws `Super.Coordination.Activities.LockNotAcquiredException`. Catch it
   if the job can do other work first.

Names are case-sensitive. A lock and a semaphore with the same name do not exclude each other.
Waiting jobs enter in no fixed order. A freed resource stays unused for up to two seconds,
which is the longest pause between two attempts.

The [sample](../samples/coordination/README.md) uses all activities on this page.

## Limit the number of jobs

**Semaphore Scope** works like Lock Scope and adds **Maximum holders**. Use the same number in
every workflow. Each job applies its own value, so the largest one decides how many jobs can
be inside.

## Run one job of a process

Put the whole process into **Ensure Single Instance**. **When running** decides what a second
job does.

- **Exit** skips the body, writes one line to the job log and continues after the scope. The
  job ends as Successful when no steps follow.
- **Wait** waits for the first job up to **Wait timeout**.
- **Fail** throws `LockNotAcquiredException` at once.

An activity cannot end a job successfully from the middle of a workflow. Steps after the scope
therefore run even when the body was skipped. Check **Entered** before steps that depend on it.
UiPath's **Terminate Workflow** is no alternative, because it
[ends the job with an exception](https://docs.uipath.com/activities/other/latest/workflow/terminate-workflow).

The scope compares process names as the Robot reports them. Jobs in other folders and tenants
count too if they use the same server. Set **Instance key** to separate them, or to let
different processes exclude each other.

You may not need this activity. If one queue trigger starts all jobs of the process, set
[Maximum number of pending and running jobs allowed simultaneously](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/queue-triggers)
to 1 on that trigger. The limit belongs to the trigger, so use the activity when people, other
triggers or the API also start the process.

## Keep a lock across steps

Prefer Lock Scope. Use **Acquire Lock** and **Release Lock** only when the work starts and ends
in different places of a workflow file, for example in two states of a State Machine. Put
Release Lock in the **Finally** block of a **Try Catch**. The pair takes the same lock as a Lock
Scope with that name, but gives less protection.

- Nothing stops the workflow when the lock is lost. Check `IsHeld` on the handle before each
  important step.
- An activity cannot block the suspension of a job after it has finished. A job that is
  suspended while it holds the lock fails with an error that asks for Release Lock.
- A lock that is still held when the workflow ends or is aborted is released then. This also
  covers an error that no **Catch** handles, because UiPath
  [skips Finally](https://docs.uipath.com/activities/other/latest/workflow/try-catch) in that case.
- The lock belongs to the workflow that took it. If that is an invoked file, the lock can end
  with the file. An [isolated file](https://docs.uipath.com/activities/other/latest/workflow/invoke-workflow-file)
  runs in another process, where the handle does not work. To protect several files, invoke
  them in the body of a Lock Scope.
- A Lock Scope with the same name in the same job waits for its own lock until it times out.

## Know the limits

### A job can lose its lock

The scope confirms its lock while the body runs. If the server no longer knows the lock or does
not answer in time, the scope cancels the body and throws `LeaseLostException`. If the server
runs and only this job cannot reach it, that happens before another job can enter. After a
restart or failover of the server, or when somebody frees the lock, another job can enter first.

Without an answer the scope gives up after 90 percent of **Lease duration**, but at least one
second before its end. The body has the rest of that time to stop, 3 seconds by default. If it
needs longer, two jobs work at the same time.

- Only waiting activities can be canceled. A step that blocks, such as a long **Invoke Code**,
  runs to its end. Synchronous steps that follow it in the same sequence can run as well. The
  scope throws after them.
- Finished steps are not undone. Check them before you repeat the work.
- The target system does not know about the lock. A job on a machine that was suspended can
  write once more after another job entered. With every provider, let the target reject a write
  that would do harm, for example with a unique key or a version column. The activities provide
  no fencing token.
- An activity that throws while it is being canceled ends the whole job. The workflow engine
  runs no Catch or Finally block in that case. The lock is still released.

If the body fails by itself, **Try Catch** receives that exception. The scope then only logs a
lost lock or a failed release.

### A crash keeps the resource busy for a while

| Provider | The Robot process ends | The machine or its network fails |
| --- | --- | --- |
| SQL Server | 2 seconds | About 45 seconds |
| PostgreSQL, Redis | **Lease duration** plus 2 seconds | The same |
| Azure Blob | **Lease duration** plus 2 seconds, in Azure up to one minute more | The same |

The times apply to a job that is already waiting. **Lease duration** is 30 seconds by default
and does not affect locks in SQL Server. Azure Blob counts whole seconds, so a fraction is cut off. A shorter
lease frees the resource sooner after a crash, but the lock is also lost sooner when the network fails.

The tests kill the process that holds the lock and measure the first column. The other values
are estimates. The 45 seconds follow from the [keep-alive settings](https://learn.microsoft.com/en-us/archive/blogs/sql_protocols/understand-special-tcpip-property-keep-alive-in-sql-server-2005)
of SQL Server on Windows, and the extra minute from [Azure's documentation](https://learn.microsoft.com/en-us/rest/api/storageservices/lease-blob).

With **Exit**, Ensure Single Instance also skips jobs that start in this time.

### A job cannot be suspended while it holds a lock

Move **Wait for Form Task and Resume**, **Resume After Delay** and similar activities before or
after the scope. Otherwise the workflow fails validation or does not start, with an error that
names both activities. The check covers the workflow file with the scope. UiPath reports
[its own error](https://github.com/UiPath/skills/blob/main/skills/uipath-review/references/rpa/long-running-workflow-issues.md)
for such an activity in an invoked file. In the Main workflow of an Orchestration Process,
place the scope inside a [No Persist Scope](https://docs.uipath.com/activities/other/latest/workflow/persistence-activities).

The check looks for the mark that UiPath puts on these activities. It recognizes those in the
[two packages that we examined](coordination-stores.md#reject-activities-that-suspend-the-job)
but has [not been tried on a Robot](robot-compatibility.md#check-the-coordination-activities).
An activity from another vendor may wait for its own signal without this mark. The job then
keeps running and holds the lock until the signal arrives.

### Stop does not interrupt a scope

Orchestrator's **Stop** [only asks the job to end](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-jobs).
A scope keeps waiting or keeps its lock. To react, run the scope beside **Should Stop** in a
**Parallel** as shown for [Retry With Backoff](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md#failures-and-cancellation).
A canceled scope releases its lock.

**Kill** leaves the workflow [a few seconds](https://docs.uipath.com/robot/standalone/2023.10/admin-guide/stopping-a-process)
to end. If the body does not stop in that time, the table above applies.

## Read the job log and telemetry

A scope that enters at once writes nothing. The other messages look like this. They show a
short hash instead of the resource name.

```text
[Super.Coordination.Activities] Lock Scope waits up to 300 s for lock bddcff67b0d4.
[Super.Coordination.Activities] Lock Scope got lock bddcff67b0d4 after 12.4 s.
[Super.Coordination.Activities] Ensure Single Instance skipped its body, because another job holds instance b80355750958.
[Super.Coordination.Activities] Lock Scope lost lock bddcff67b0d4 before it was released. Another job may have entered.
[Super.Coordination.Activities] Lock Scope could not confirm the release of lock bddcff67b0d4. Redis did not answer in time. Other jobs may wait until the server frees it.
```

.NET listeners can subscribe to the `ActivitySource` and the `Meter` with the name
`Super.Coordination.Activities`. The Application Insights extension does not collect them.

| Signal | Name | Content |
| --- | --- | --- |
| Histogram in seconds | `super.coordination.wait.duration` | One value per activity run, from its start to the server's decision |
| Counter | `super.coordination.leases.lost` | Locks and [claims](run-once.md) that ended before the job released them |
| Span | `AcquireLease` | The same time as the histogram value |

| Tag | Signals | Values |
| --- | --- | --- |
| `coordination.primitive` | All | `lock`, `semaphore`, `instance`, [`step`](run-once.md#read-the-job-log-and-telemetry), or [`limit` and `circuit`](resilience.md#read-the-job-log-and-telemetry) |
| `coordination.provider` | All | `sql_server`, `postgresql`, `redis` or `azure_blob`. State that only one job shares is `in_memory`. |
| `coordination.outcome` | Histogram and span | `acquired`, `busy`, `done`, `failed` or `canceled`. A skipped Run Once is `done`. |
| `coordination.contended` | Histogram and span | `true` when other jobs held the resource at one attempt or more |
| `coordination.resource` | Span | The short hash from the job log |
| `coordination.attempts` | Span | Number of attempts |

## Find the holder

The server stores `super:lock:` followed by the SHA-256 hash of the resource name. A semaphore
uses `super:semaphore:` and Ensure Single Instance `super:instance:`. The log shows the first 12
characters of the hash. This PowerShell command calculates it from the name.

```powershell
(Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes('finance/ledger')))).Hash.ToLower()
```

- **SQL Server** shows the machine that holds a lock. The query needs the permission
  `VIEW SERVER STATE`, or `VIEW SERVER PERFORMANCE STATE` from SQL Server 2022 on.

  ```sql
  SELECT l.resource_description, s.session_id, s.host_name, s.login_time
  FROM sys.dm_tran_locks AS l JOIN sys.dm_exec_sessions AS s ON s.session_id = l.request_session_id
  WHERE l.resource_type = 'APPLICATION' AND s.program_name = 'Super.Coordination.Activities';
  ```

- **PostgreSQL** has one row per lock in `super.coordination`, and one per holder of a semaphore. The
  column `resource_key` ends with `:` and a number. `expires_at` shows when the lease ends.
- **Redis** keeps a sorted set per resource. `ZRANGE <key> 0 -1 WITHSCORES` lists random holder
  IDs and when each lease ends, in Unix milliseconds.
- **Azure Blob** uses `/` instead of `:` and adds a number, as in `super/lock/<hash>/0`. The
  portal shows the lease state of the blob.

You can free a resource by ending the SQL Server session, deleting the PostgreSQL row or the Redis key, or breaking the
lease of the blob. Another job can then enter although the first one still works. That one
notices the loss at its next check, after up to 3 seconds with SQL Server and a third of
**Lease duration** with the others.

## Solve problems

Messages contain an error code and no server names, because the original text can reveal parts
of the connection string.

| Message | What to do |
| --- | --- |
| `did not get lock … because other jobs kept it` | [Find the holder](#find-the-holder), shorten its body or raise **Wait timeout**. |
| `would wait for its own job` | A scope around this one uses the same resource name and provider. Remove the inner scope or rename its resource. |
| `cannot be suspended or pass its handle to an isolated workflow` | Run **Release Lock** before that step, or [use a Lock Scope](#keep-a-lock-across-steps). |
| `The server took longer to answer than the lease lasts` | Raise **Lease duration** or use a server that answers faster. |
| `needs the Microsoft.Data.SqlClient package`, `needs the Npgsql package` or `does not support the .NET version` | Add or change the driver for [SQL Server](#sql-server) or [PostgreSQL](#postgresql). |
| `The SQL Server driver could not load its native library` | Restore the packages of the project. The package folder needs `Microsoft.Data.SqlClient.SNI.runtime` with files for the platform in the message. |
| `connection string needs a database name` | Add `Database=` and the same name in all jobs. A lock is only valid in one database. |
| `The table super.coordination is missing` | Run [the script](run-once.md#prepare-the-server) in this database. |
| `The SQL Server request failed (error 18456)` or `(error 4060)` | The login was refused, or it cannot open the database. |
| `(error -2146893019)` | The robot does not trust the [certificate of the server](https://learn.microsoft.com/en-us/troubleshoot/sql/database-engine/connect/error-message-when-you-connect). |
| Other SQL Server errors such as 0, 2, 53, 10060, 10061 and 11001 | The server is [not reachable](https://learn.microsoft.com/en-us/troubleshoot/sql/database-engine/connect/network-related-or-instance-specific-error-occurred-while-establishing-connection). Check its name, port and firewall. |
| `The PostgreSQL request failed (error 28P01)` or `(error 3D000)` | The login was refused, or the database does not exist. |
| `(error 42501)` | The login is not in the role `super_coordination`. |
| Other [PostgreSQL codes](https://www.postgresql.org/docs/current/errcodes-appendix.html), or a name such as `ConnectionRefused`, `HostNotFound` or `TimeoutException` | A name means that the server is not reachable. Check its name, port and firewall. |
| `Cannot connect to Redis (UnableToConnect)` | Check host, port and `ssl=true`. |
| `Cannot connect to Redis (AuthenticationFailure)` | Check `user` and `password`. |
| `Redis rejected the request (NOPERM)` | Allow the user the keys `super:*`, the commands `ECHO`, `PING`, `EVAL`, `EVALSHA` and `SCRIPT LOAD`, and those in the scripts of [RedisStore.cs](../src/Super.Coordination.Activities/Stores/RedisStore.cs). |
| `The connection to Redis ended` | The server or a firewall closed the connection. Run the job again, and check both if it happens often. |
| `Redis did not answer in time` | A call may take five seconds. Set `asyncTimeout` in the connection string if a remote server needs longer. |
| `Azure Storage rejected the request (403 …)` | The token expired, does not belong to the container or lacks **Write**. |
| `The Robot did not report a process name` | Set **Instance key**. |

See [how the stores work](coordination-stores.md) for the protocol of each server and the
decision about its dependencies. [Locks with Orchestrator alone](orchestrator-lock-spike.md)
explains why there is no provider that needs no server.
