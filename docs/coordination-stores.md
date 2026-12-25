# ADR · Keep locks on a server that the robots already use

**Accepted 2026-12-23 for [COO-01](https://github.com/marius-bughiu/super-activities/issues/69) and extended
for [COO-02](https://github.com/marius-bughiu/super-activities/issues/70) and
[COO-03](https://github.com/marius-bughiu/super-activities/issues/74).**
[Locks between robots](coordination.md), [Run a step once](run-once.md) and [Rate limits and circuit breakers](resilience.md) explain the use in workflows. This page is for changes
to `M.Super.Coordination.Activities`.

## Decision

- One .NET 6 package has all activities and supports SQL Server, PostgreSQL, Redis and Azure Blob.
  Finished steps, rate limits and circuits need one of the first three.
- Its only client library is StackExchange.Redis. It needs no other Super package, because the
  connection is an input and log lines go to the Robot runtime as in Retry With Backoff.
- SQL Server and PostgreSQL use the driver of the UiPath project, which the store loads by name.
- Both databases have the same table, created by a script. PostgreSQL also keeps its locks there.
- Azure Blob uses three REST calls and the token in the container URL.
- Our own code renews a lock and decides when it is lost.
- [Orchestrator alone](orchestrator-lock-spike.md) cannot provide a safe lock.

### Dependencies

These are the packages that each client adds to an empty project, counted after a restore.

| Client | Project | Packages | Remarks |
| --- | --- | --- | --- |
| StackExchange.Redis 2.7.33 | .NET 6 | 4 | Version 3 has no .NET 6 assembly. |
| Microsoft.Data.SqlClient 5.2.3 | .NET 6 | 38 | Last line for .NET 6, without support since August 2025. |
| Microsoft.Data.SqlClient 6.1.8 | .NET 8 | 30 | No code for .NET 6. |
| Azure.Storage.Blobs 12.24.1 | .NET 6 | 13 | Brings Azure.Core. |
| Npgsql 8.0.9 | .NET 6 | 7 | Raises DiagnosticSource to 8, so our package does not bring it. |

No SQL Server driver fits every project. NuGet gives a .NET 6 project the 6.1 driver
without code, and nothing fails until the first connection. `UiPath.Database.Activities` 2.1.1
uses 5.2.1 and version 3.1.0 uses 6.1.8. A version of our own would compete with
these, also in every project that only uses Redis. A package per provider would keep that
question and add a release for each one. So the project brings the driver, and the activity
names the right version when it is missing or has no code.

The package leaves Azure.Core, SqlClient and DiagnosticSource in a project as they are.
[A test](../tests/Super.Coordination.Activities.Tests/DiagnosticsTests.cs) fails if our assembly
needs a newer DiagnosticSource than the oldest Robot has. A newer one
[does not load there](app-insights-exporter.md#binding-experiment).

### DistributedLock

[DistributedLock](https://github.com/madelson/DistributedLock) supports the same servers. We
checked its source at [version 2.8.4](https://github.com/madelson/DistributedLock/tree/7dc378abe61215487335f7204e708e93ec40ffe2)
and did not use it.

- It reports a lost Redis or Azure lock too late. Its [monitor](https://github.com/madelson/DistributedLock/blob/7dc378abe61215487335f7204e708e93ec40ffe2/src/DistributedLock.Core/Internal/LeaseMonitor.cs)
  compares the time only between two renewals and waits for a renewal that hangs. In a
  measurement with a Garnet server and dropped network traffic, a second client got the lock
  after 30.2 seconds. The first one was told after 33.0 seconds.
- Its current SQL Server package requires SqlClient 6.1.4 and DiagnosticSource 10. An older one
  fits .NET 6 but keeps a query of one minute running to notice a lost connection.
- An unreachable Redis can [look like a busy lock](https://github.com/madelson/DistributedLock/issues/242).
- The parts we need are small. The store has one SQL batch or three Lua scripts for a lock, and steps
  need the connections as well.

## How a lock is kept

An activity uses one [LeaseSession](../src/Super.Coordination.Activities/Stores/LeaseSession.cs),
which owns one [store](../src/Super.Coordination.Activities/Stores/ICoordinationStore.cs). The
session has all timing rules, and the store only talks to its server.

- **Wait.** The first attempt is immediate. Pauses grow from 200 milliseconds to two seconds and
  are partly random. There is no queue on the server.
- **Renew.** The server's clock decides when a lease ends. The job counts on its own clock from
  the time before it sent the last confirmed request, so it always ends its count first. The
  next request is due by the same count. After a slow answer it follows at once.
- **Search.** Azure Blob may need one request per holder to find a free place. The count starts
  with the request that found it, because a long search would use up the lease.
- **Lose.** A lock is lost when the server says so, or at 90 percent of the lease without an
  answer, but at least one second before its end. The rest is time for the body to stop. An error
  or a timeout alone is no loss. The body does not start if the lock is lost by then, for example
  because the workflow was busy.
- **Release.** The activity waits up to two seconds for the server and then continues in the
  background, because the Robot ends a canceled job after about three seconds.

| Server | The server keeps the lock for | The job asks every | The job gives up after |
| --- | --- | --- | --- |
| SQL Server | The life of the connection | 3 seconds | 13.5 seconds without an answer |
| PostgreSQL, Redis, Azure Blob, and SQL Server for steps | **Lease duration** | A third of it | 90 percent of it, or one second before its end if that is earlier |

A store must throw `CoordinationStoreException` when its server does not answer within seconds.
Otherwise an outage would look like a busy lock. The same applies when a client library cancels
a request by itself, as StackExchange.Redis does when the connection breaks. Only the job's own
cancellation may look like one. Messages keep the error code only, because client libraries put
hosts, logins or parts of the connection string into theirs. When an attempt ends without an
answer, the store still sends a release, because the server may have granted the lock.

## What each server stores

Every name becomes `super:<primitive>:<SHA-256 of the name>`. This fits all servers and keeps
business data out of them. Never change the format. Jobs with an older package version would no
longer meet the new ones. [ResourceKeyTests](../tests/Super.Coordination.Activities.Tests/ResourceKeyTests.cs)
has the expected values.

- **SQL Server** takes an application lock with session ownership on a connection without
  pooling and automatic reconnects. A semaphore tries one lock name per holder. `APPLOCK_MODE`
  confirms the lock. The time of the lock is the time of the connection. Replicas and databases
  do not share locks. The store therefore always asks for the primary replica and refuses a
  connection string without a database name.
- **PostgreSQL** has one row per lock and one per holder of a semaphore in the table for steps. The
  number of the holder is part of the key.
- **Redis** has a sorted set per name with a random ID per holder and the end of its lease as
  score. The scripts read `TIME` on the server, which [Redis 5 and later allow before a
  write](https://redis.io/docs/latest/develop/programmability/eval-intro/#script-replication).
  Each script must run as one step. Requests go to the primary only. A scope never shares its
  connection. After a release without errors the connection waits up to 30 seconds for the next
  scope with the same connection string, because opening one takes several round trips.
- **Azure Blob** leases an empty blob per name and holder. The first job creates it. The client
  records no trace and follows no redirect, because the URL contains the token. All scopes
  share its HTTP connections.

## Reject activities that suspend the job

A scope blocks persistence. A UiPath activity that waits for a suspension could then hang in the
body and keep the lock. [SuspendGuard](../src/Shared/Scopes/SuspendGuard.cs)
finds these activities by the full names of two attributes, so the package needs no reference
to UiPath's activities. The [connection scopes](messaging.md) for message brokers use the same file.

We read the attributes from the metadata of the published packages on 2026-12-23. Those of
`UiPath.System.Activities` are in its two runtime packages.

| Package | Activities | `PersistentActivityAttribute` | `ValidatePersistenceDependsOnAttribute` |
| --- | --- | --- | --- |
| `UiPath.Persistence.Activities` 1.13.0 | **Resume After Delay** and the five **Wait for … and Resume** activities | Yes | No |
| `UiPath.System.Activities` 26.12.0 | **Wait for Job and Resume** | Yes | No |
| `UiPath.System.Activities` 26.12.0 | **Run Job** | Yes | `ExecutionMode`, `Suspend` |

The guard rejects the real types of these activities and accepts **Create Form Task** and the
other two modes of **Run Job**. For this check the types were loaded without running them. A run
on a Robot is [still open](robot-compatibility.md#check-the-coordination-activities).

UiPath does not document these names. Before a release, read them again from the current version
of both packages, for example with `MetadataLoadContext`, and compare them with the copies in
[PersistenceTests](../tests/Super.Coordination.Activities.Tests/PersistenceTests.cs).

## How a step is remembered

A step has one record with a random owner, an end time, a mark for finished steps and optional
outputs. [RecordRequest](../src/Super.Coordination.Activities/Stores/RecordRequest.cs) lists the operations.
Every store decides about one request in one atomic step and by the clock of the server.

| Operation | Succeeds when | Effect |
| --- | --- | --- |
| Claim | No record exists, or it has expired | A new owner until **Lease duration** ends |
| Renew | The owner matches and the claim has not expired | A later end |
| Complete | No live record of another owner exists | Done until **Retention** ends, with the outputs |
| Release | The owner matches and the step is not done | No record |
| Mark | As for Claim | Done until **Retention** ends |
| Clear | The step is done | No record |

- Each attempt has its own owner. A job that wakes up after a takeover can therefore change nothing.
- A job can complete its step after its claim has ended, for example after a short network failure. The step
  has happened, and refusing the result would only repeat it. The record can be missing by then, because
  Redis and the cleanup delete expired ones. A missing or expired record is therefore no takeover. Only a live
  claim or result of another job is.
- A repeated Complete succeeds again, because the first answer can get lost. The activity tries it every
  second until its claim would end.
- Run Once waits, renews and gives up with the same `LeaseSession` as a lock.
  [Claim](../src/Super.Coordination.Activities/Stores/Claim.cs) turns a record into a lease.
- The key that is hashed starts with the scope and the length of its owner. No queue item can
  therefore produce the key of another one. Never change this format either.

[RecordContract](../tests/Super.Coordination.Activities.Tests/Support/Records.cs) checks these rules on
each server and on the stand-ins of the unit tests.

### SQL Server and PostgreSQL

Both have the table `super.coordination` with a primary key on the name. SQL Server locks the row, or the
gap for a missing one, with `UPDLOCK, HOLDLOCK` and then reads its clock. PostgreSQL uses
[`INSERT … ON CONFLICT DO UPDATE`](https://www.postgresql.org/docs/current/sql-insert.html#SQL-ON-CONFLICT)
with a condition on the end time. The second of two jobs waits for the first one and then checks the
new row. The end time compares with `clock_timestamp()`, because
[`now()` is the start of the transaction](https://www.postgresql.org/docs/current/functions-datetime.html#FUNCTIONS-DATETIME-CURRENT)
and would lie before that wait. The statement cannot read a row that appeared during the wait, so the store
asks once more when the answer is empty.

An administrator runs the script. We left out a setting that creates the table from a job. Every
robot would need the right to create tables for it, and all of them would do so at the same time.

### Locks in PostgreSQL

Locks and semaphores use claims in the same table and not `pg_try_advisory_lock`.

- An advisory lock belongs to a session. [PgBouncer](https://www.pgbouncer.org/features.html) gives
  each transaction another session in its transaction mode, so the lock would stay behind or
  protect nothing. A workflow cannot notice that.
- A claim survives a new connection and a restart of the server.
- One mechanism serves locks and steps, with the same table, role and tests.

The price is the script and a resource that stays busy for **Lease duration** after a crash. A database
connection would end sooner. The store sets `No Reset On Close=true` as
[Npgsql asks for with a transaction pooler](https://www.npgsql.org/doc/compatibility.html), and `Enlist=false`, so that a
transaction in the workflow does not undo a claim. We have not tested with PgBouncer.

SQL Server keeps its application locks. They need no table and end with the connection.

### Azure Blob

A lease and the metadata of a blob could hold the same record. But a claim would take several requests,
the token would need read permission and nothing would delete old blobs except a policy of the
storage account. The activities refuse this provider during validation.

## Rate limits and circuits

[Rate Limit Scope and the circuit activities](resilience.md) add three operations to `ICoordinationStore`:
`Take`, `Read` and `Swap`. They need no new table. A limit or circuit is one more row in
`super.coordination`, or one key in Redis, and expires like the others.

**Rate limit.** The record is only the time at which the bucket will be full again. `Take` moves it by the time
that one permit needs to come back and refuses if it would then be too far away. The job calculates its start time
from the answer. This is the [virtual scheduling](https://en.wikipedia.org/wiki/Generic_cell_rate_algorithm) form of a
token bucket. It allows the same starts as counting tokens, but needs no polling and serves the jobs in order.

- `System.Threading.RateLimiting` counts tokens in the memory of one process and adds them with a timer. We only
  read its algorithm.
- The time per permit is rounded up to whole milliseconds. Rounding never allows more than the limit.
- A permit of a canceled job stays used. Giving it back would move jobs that already have their start time.
- PostgreSQL decides on the newest row, but the rest of the statement still sees the row from before a wait for other
  jobs. A refusal with that older row would tell a time that is too short or even negative. The statement gives no
  answer then, and the store repeats it.
- A scope that had to wait looks for circuits among the execution properties of the workflow and asks them again.
  Otherwise all jobs in the queue would still call a system that failed in the meantime.

**Circuit.** The rules are in one C# class, `Circuit`, and not in each server's language. A job reads the state with
the server's time, calculates the new one and writes it with `Swap`. The server accepts it only if the state is
still the one that was read. Otherwise the job starts again after a short random pause. One change at a time therefore
wins, which also selects the one job that tests a half-open circuit.

- The lease of a test is counted as for a lock, from the time before the job read the state. Half of it must be left when
  the answer arrives, because the first renewal can take as long. Then the body starts.
- A closed circuit without a failure costs one request. Successes are not counted, so there is no failure ratio.
  [Polly](https://www.pollydocs.org/strategies/circuit-breaker.html) needs at least 100 calls in 30 seconds by default to
  judge a ratio. Robots make fewer calls, so a number of failures is easier to choose.
- The names closed, open and half-open and the property `RetryAfter` are the same as in Polly.
- The text of a circuit is `open until|tester|lease until|failure times`. Newer releases must still read it, because
  jobs with different versions share one server.

**Memory of one job.** Each operation checks its own key and looks at two other records in turn to remove expired
ones. The time per operation therefore does not grow with the number of names.

**Azure Blob** cannot take part. It has a compare-and-swap with ETags, but the token would need read permission too,
its clock is only in response headers with whole seconds, and old state would stay forever.

| Need | Redis | SQL Server and PostgreSQL |
| --- | --- | --- |
| Time | `TIME` in a script | `SYSUTCDATETIME()` or `clock_timestamp()` after the row is locked |
| One atomic change | One script per operation | One batch or statement |
| State that outlives the job | A key with an expiry | A row in the table of the schema scripts, which must stay safe to repeat |

## Test with real servers

The unit tests replace the servers on every system. [BackendTests](../tests/Super.Coordination.Activities.Tests/BackendTests.cs)
need real ones and are skipped without a connection string. They start several processes, kill
the one that holds the lock and measure how long another one waits.

```bash
export $(python3 -B tools/coordination/servers.py)
dotnet test tests/Super.Coordination.Activities.Tests -f net10.0 --filter FullyQualifiedName~BackendTests
docker rm --force super-redis super-azurite
```

The script starts Valkey and Azurite in Docker with random credentials. Add `redis` to use
Redis 7.2. For SQL Server set `SUPER_COORDINATION_SQLSERVER` to the connection string of an empty
database on a test server, and run `Schema/sqlserver.sql` there. The login must own the database. One test
ends the session of another job, so it also needs `ALTER ANY CONNECTION` and `VIEW SERVER STATE`.
For PostgreSQL run `Schema/postgresql.sql`, add a login to the role and set `SUPER_COORDINATION_POSTGRESQL`.

Without Docker, the Redis tests also run on Garnet. Start it with `--lua --lua-transaction-mode`.
Without the second option the scripts of several clients overlap. When 8 connections to
Garnet 2.2.14 asked at the same moment, more than one got the lock in 177 of 2,000 rounds.
With the option it never happened in 6,000 rounds.

CI runs all backend tests. Windows uses the LocalDB that comes with Visual Studio on the runner image.
Linux uses the PostgreSQL of the runner image, and Azurite with Redis 7.2 on .NET 8 and Valkey on .NET 10.
[ci.yml](../.github/workflows/ci.yml) runs the schema scripts first, and they run again to show that this
is safe. The login for PostgreSQL has only the role from the script, and a test uses each SQL Server
statement with that role. A missing server fails the job through `SUPER_COORDINATION_REQUIRED`. None of these needs the acceptance of a license.

Update these versions by hand. Dependabot does not read the digests, and
[its settings](../.github/dependabot.yml) leave these packages alone except for security updates.

- The image digests are in [servers.py](../tools/coordination/servers.py).
- StackExchange.Redis stays at the lowest version that has what we use. A newer one can add
  packages to every project.
- The tests use Npgsql 8.0, which also has .NET 6 assemblies, and 10.0. Its `PostgreSQL` license is on
  the list in [dependencies.yml](../.github/workflows/dependencies.yml) for this purpose.
- The tests use `Microsoft.Data.SqlClient` 5.2 as the last driver for .NET 6, and 6.1. They leave
  out its native network library for Windows, because the license check rejects its terms, and
  switch the driver to its managed network code.

[One test](../tests/Super.Coordination.Activities.Tests/NativePackageTests.cs) starts a process like a workflow
host, where nothing says where native files are. It checks with another library in the place of the real one that the
driver gets the file from the package folder.

These tests do not cover two physical machines, a failover, a cloud service or the real native
library, which the driver uses by default on Windows. The
[open checks](robot-compatibility.md#check-the-coordination-activities) list what is left.
