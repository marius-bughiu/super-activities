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
- Add **Rate Limit Scope** to [share a rate limit](https://github.com/marius-bughiu/super-activities/blob/main/docs/resilience.md)
  between jobs. Waiting jobs start in order and do not poll the server.
- Add **Circuit Breaker Scope**, **Get Circuit State** and **Reset Circuit** to stop calls to a system that failed in
  any job. After a break one job tests it. Retry With Backoff does not retry an open circuit.
- Keep rate limits and circuits in the memory of one job if no server is needed.
- Use your SQL Server, PostgreSQL, Redis or Valkey, or an Azure Blob container to decide who enters.
  Azure Blob supports locks only and no steps, rate limits or circuits. The package contains the table scripts for the two databases.
- Find the native library of the SQL Server driver in the package folder if the workflow host does not.
- Report waits in the job log and send wait times, lost locks and circuit changes to .NET telemetry listeners.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Coordination.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.
