# ADR · Keep locks on a server that the robots already use

**Accepted 2026-12-23 for [COO-01](https://github.com/marius-bughiu/super-activities/issues/69).**
[Locks between robots](coordination.md) explains the use in workflows. This page is for changes
to `M.Super.Coordination.Activities`.

## Decision

- One .NET 6 package has the five activities and supports SQL Server, Redis and Azure Blob.
- Its only client library is StackExchange.Redis. It needs no other Super package, because the
  connection is an input and log lines go to the Robot runtime as in Retry With Backoff.
- SQL Server uses the driver of the UiPath project, which the store loads by name.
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
| Npgsql 8.0.9 | .NET 6 | 7 | Raises DiagnosticSource to 8. Its license is not on our list. |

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
- The parts we need are small. The store has one SQL batch or three Lua scripts, and later
  activities need the connections for more than locks.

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
| Redis, Azure Blob | **Lease duration** | A third of it | 90 percent of it, or one second before its end if that is earlier |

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
body and keep the lock. [SuspendGuard](../src/Super.Coordination.Activities/SuspendGuard.cs)
finds these activities by the full names of two attributes, so the package needs no reference
to UiPath's activities.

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

## Add the next activities

[Run Once](https://github.com/marius-bughiu/super-activities/issues/70) and
[shared rate limits and circuit breakers](https://github.com/marius-bughiu/super-activities/issues/74)
extend `ICoordinationStore` with their operations. They reuse the connection, the error rules,
the key format and the way tests replace the server. The interface is internal, so it can
change until then.

| Need | Redis | SQL Server |
| --- | --- | --- |
| Time | `TIME` in a script | `SYSUTCDATETIME()` in a statement |
| One atomic change | One script per operation | One statement or transaction |
| State that outlives the job | A key with an expiry | A table with a schema script |

- An application lock vanishes with its connection. SQL Server therefore needs a table for a
  claim, a token bucket or the state of a circuit, and a login that may use it.
- Azure Blob needs several requests to read and change a state. Decide per activity whether to
  support it.
- Retry With Backoff already ends its attempts on
  `Super.Coordination.Activities.CircuitOpenException`. Use exactly this name for an open circuit.

### PostgreSQL

It is not included. The client Npgsql has the `PostgreSQL` license, which is not among the
[allowed licenses](../.github/workflows/dependencies.yml). The repository owner decides that
first, also for a client that only tests use. The project could then supply Npgsql like the
SQL Server driver. `SqlStore` uses the ADO.NET base classes, so the new parts are
`pg_try_advisory_lock` with a 64-bit key and the settings that make the server notice a
lost client.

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
Redis 7.2. For SQL Server set `SUPER_COORDINATION_SQLSERVER` to the connection string of a
database on a test server. One test ends the session of another job, so the login needs
`ALTER ANY CONNECTION` and `VIEW SERVER STATE`.

Without Docker, the Redis tests also run on Garnet. Start it with `--lua --lua-transaction-mode`.
Without the second option the scripts of several clients overlap. When 8 connections to
Garnet 2.2.14 asked at the same moment, more than one got the lock in 177 of 2,000 rounds.
With the option it never happened in 6,000 rounds.

CI runs all backend tests. Windows uses the LocalDB that comes with Visual Studio on the runner image.
Linux uses Azurite with Redis 7.2 on .NET 8 and Valkey on .NET 10. A missing server fails the
job through `SUPER_COORDINATION_REQUIRED`. None of these needs the acceptance of a license.

Update these versions by hand. Dependabot does not read the digests, and
[its settings](../.github/dependabot.yml) leave both packages alone except for security updates.

- The image digests are in [servers.py](../tools/coordination/servers.py).
- StackExchange.Redis stays at the lowest version that has what we use. A newer one can add
  packages to every project.
- The tests use `Microsoft.Data.SqlClient` 5.2 as the last driver for .NET 6, and 6.1. They leave
  out its native network library for Windows, because the license check rejects its terms, and
  switch the driver to its managed network code.

These tests do not cover two physical machines, a failover, a cloud service or that native
library, which the driver uses by default on Windows. The
[open checks](robot-compatibility.md#check-the-coordination-activities) list what is left.
