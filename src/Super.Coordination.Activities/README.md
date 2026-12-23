![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Coordination.Activities

**Lock Scope** lets one job at a time run its body, on any number of robots. **Semaphore Scope**
admits a limited number of jobs. **Ensure Single Instance** skips, delays or fails a job while
another job of the same process runs. Your SQL Server, Redis or Azure Blob container decides
who enters. The package works in Windows and cross-platform projects without Super Initialize.

## Protect a step

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) for the
   Studio designer dependency and install this package.
2. For SQL Server the project needs a driver. `UiPath.Database.Activities` brings it along.
   Without that package add `Microsoft.Data.SqlClient` 6.1, or 5.2 if the project targets .NET 6.
   The connection string must name the database.
3. Save the connection string as the password of an Orchestrator Credential asset. Read it with
   [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
4. Add **Lock Scope**. Select **Provider**, bind **Connection string** to the password and set
   **Resource** to a name that all competing jobs share.
5. Move the steps that use the resource into **Body**.

The scope waits up to five minutes for other jobs and then throws `LockNotAcquiredException`.
It releases the lock when the body succeeds, fails or is canceled.
The [sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/coordination)
uses all activities of this package.

## Know the limits

- A job can lose its lock, for example when the network fails or the server restarts. The scope
  then cancels the body and throws `LeaseLostException`. A step that blocks still runs to its
  end. After a server restart another job can enter before the scope notices. Let the target
  system reject a second write that would do harm.
- After a crash the resource stays busy. SQL Server frees it when the connection ends, the
  others after **Lease duration**, which is 30 seconds by default.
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

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Coordination.Activities.dll` against the release workflow and commit.
