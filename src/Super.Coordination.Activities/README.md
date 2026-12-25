![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Coordination.Activities

**Lock Scope** lets one job at a time run its body, on any number of robots. **Semaphore Scope**
admits a limited number of jobs. **Ensure Single Instance** skips, delays or fails a job while
another job of the same process runs. **Run Once** keeps a retried job from repeating a side effect.
**Rate Limit Scope** and **Circuit Breaker Scope** protect a system that many robots call.
Your SQL Server, PostgreSQL, Redis or Azure Blob container decides who enters. The package works in Windows and cross-platform projects without Super Initialize.

## Protect a step

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. For SQL Server the project needs a driver. `UiPath.Database.Activities` brings it along.
   Without that package add `Microsoft.Data.SqlClient` 6.1, or 5.2 if the project targets .NET 6.
   The connection string must name the database. PostgreSQL needs `Npgsql` 8.0 and
   [a table](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-once.md#prepare-the-server).
3. Save the connection string as the password of an Orchestrator Credential asset. Read it with
   [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
4. Add **Lock Scope**. Select **Provider**, bind **Connection string** to the password and set
   **Resource** to a name that all competing jobs share.
5. Move the steps that use the resource into **Body**.

The scope waits up to five minutes for other jobs and then throws `LockNotAcquiredException`.
It releases the lock when the body succeeds, fails or is canceled.
The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/coordination)
uses the lock activities, **Run Once** and the scopes for API calls.

## Run a side effect once

1. For SQL Server or PostgreSQL let an administrator run `sqlserver.sql` or `postgresql.sql` from the folder
   `content/schema` of this package. Redis needs no preparation.
2. Put the side effect, such as a posting, into the body of **Run Once**.
3. Set **Key** to a text that every attempt shares, for example `INV-4711/post`.

Later jobs skip the body for 30 days. A failed body can run again, and a second job waits while the
first one works. **Was Step Done**, **Mark Step Done** and **Clear Idempotency Key** work with the
same records.

A crash between the side effect and the end of the body repeats the step. Send the key to the
target system as well if it accepts idempotency keys. The
[Run Once guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-once.md)
explains how to choose keys and how to return values from a skipped step.

## Protect a system from too many calls

1. Put the call into **Rate Limit Scope**. Set **Permits** and **Interval** to what the system allows for all jobs
   together. Waiting jobs get their start times in order. After five minutes without a permit the scope
   throws `RateLimitExceededException`.
2. Put that scope into **Circuit Breaker Scope**. After five failures within one minute in any job no new call starts for
   one minute, and jobs get a `CircuitOpenException` instead. This includes jobs that wait for a permit. Then one job tests
   the system for all others.
3. Put both into **Retry With Backoff** of
   [M.Super.Activities](https://www.nuget.org/packages/M.Super.Activities) if a call should be repeated. It stops when the
   circuit is open.

Redis, SQL Server 2016 or later and PostgreSQL can share this state. Azure Blob cannot. Set **Shared by** to This job
to keep it in the memory of one job without a server. **Get Circuit State** and **Reset Circuit** help to monitor and repair.
The [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/resilience.md) explains which failures
count and how to set up **HTTP Request**.

## Know the limits

- A job can lose its lock, for example when the network fails or the server restarts. The scope
  then cancels the body and throws `LeaseLostException`. A step that blocks still runs to its
  end. After a server restart another job can enter before the scope notices. Let the target
  system reject a second write that would do harm.
- After a crash the resource stays busy. SQL Server frees it when the connection ends, the
  others after **Lease duration**, which is 30 seconds by default. This also applies to each step.
- Outputs of Run Once are off by default. The server stores them as readable text, so they can expose
  personal data.
- A job cannot be suspended inside a scope. Validation rejects activities such as
  **Wait for Form Task and Resume** there. This was checked against the metadata of UiPath's
  packages, but not yet in Studio.
- Steps after **Ensure Single Instance** run even when it skipped its body. Put the whole
  process into it.

Read the [guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/coordination.md)
for the setup of each server, all limits, telemetry and solutions for common errors. Runs on
a licensed Robot and in Studio are [still open](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#check-the-coordination-activities).

## Package reference

Open `content/docs/overview.md` in the package for the reference of each activity. Studio
versions that mirror package docs also expose this file at
`.local/docs/packages/M.Super.Coordination.Activities/overview.md`.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Coordination.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Coordination.Activities.dll` against the release workflow and commit.
