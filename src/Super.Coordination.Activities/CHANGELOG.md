# M.Super.Coordination.Activities

## Unreleased

- Add **Lock Scope** and **Semaphore Scope** to [limit how many jobs](https://github.com/marius-bughiu/super-activities/blob/main/docs/coordination.md)
  on different robots use a resource at the same time.
- Add **Ensure Single Instance** to skip, delay or fail a job while another job of the same
  process runs.
- Add **Acquire Lock** and **Release Lock** for a lock that spans several steps.
- Add **Run Once** to [skip a side effect](https://github.com/marius-bughiu/super-activities/blob/main/docs/run-once.md)
  that an earlier job has finished, with optional outputs for later steps.
- Add **Was Step Done**, **Mark Step Done** and **Clear Idempotency Key** to read and change these records.
- Use your SQL Server, PostgreSQL, Redis or Valkey, or an Azure Blob container to decide who enters.
  Azure Blob supports locks only. The package contains the table scripts for the two databases.
- Report waits in the job log and send wait times and lost locks to .NET telemetry listeners.
