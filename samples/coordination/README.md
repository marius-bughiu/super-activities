# Share a ledger, never post twice and protect an API

Four Visual Basic workflows show the [coordination activities](../../docs/coordination.md).
They only write text, so you can run them before you add your own steps.

| Workflow | What it shows |
| --- | --- |
| [PostInvoices.xaml](PostInvoices.xaml) | **Ensure Single Instance** skips the job while another one of the same process runs. Inside, **Semaphore Scope** admits two jobs to the OCR steps and **Lock Scope** protects the ledger. |
| [CloseMonth.xaml](CloseMonth.xaml) | **Acquire Lock** and **Release Lock** keep the same ledger locked across several steps. The workflow checks the lock again before the last one. |
| [PostQueueItem.xaml](PostQueueItem.xaml) | Two **Run Once** scopes post an invoice and send its confirmation. When the queue item is retried, only the unfinished step runs. The document number comes back from the first run. |
| [CallApi.xaml](CallApi.xaml) | **Rate Limit Scope** starts at most ten calls per minute on all robots. **Circuit Breaker Scope** stops them when the API fails, and **Retry With Backoff** repeats a failed call. |

## Set up a test process

1. [Set up the local build](../README.md) of `M.Super.Coordination.Activities`.
   Only `CallApi.xaml` also needs `M.Super.Activities` from the same build.
   Check for `UiPath.System.Activities` and copy the workflows into the project.
2. The files use Redis. For another server change **Provider** in all activities. SQL Server
   and PostgreSQL also need [a driver](../../docs/coordination.md#sql-server). For
   `PostQueueItem.xaml` and `CallApi.xaml` they need [the table](../../docs/run-once.md#prepare-the-server) too.
3. Create an Orchestrator **Credential** asset with the connection string of a test server as
   its password.
4. In Main read the asset with [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
   Bind the password to a `SecureString` variable.
5. Call `PostInvoices.xaml` with **Invoke Workflow File**. Pass the variable as `in_Connection` and
   bind `out_Ran` to a Boolean variable.

## Watch two jobs

1. Add a **Delay** of one minute next to `Ledger updated`.
2. Start the process twice, on two robots or on one that runs both jobs at the same time.
3. The first job writes `Scans read` and `Ledger updated`. The second one ends as Successful. Its
   log says that Ensure Single Instance skipped the body, and `out_Ran` is false.
4. Start a process that calls `CloseMonth.xaml` during the delay. It waits for the ledger, writes
   this to the job log and continues when the first job releases the lock.

## Retry a queue item

1. In the process that works on the queue, call `PostQueueItem.xaml` with **Invoke Workflow File**
   after **Get Transaction Item**. Pass the connection as `in_Connection`.
2. Pass `transactionItem.Reference` as `in_Reference`. An item without a reference fails before the posting.
   [Choose the key](../../docs/run-once.md#choose-the-key) explains why. Replace `Invoices` in the two
   **Key** properties with the name of your queue.
3. Replace the first **Write Line** and **Assign** with your posting. If the target system accepts an
   idempotency key, send it `"Invoices/" + in_Reference + "/post"` as well.
4. Let the confirmation fail once, for example with a **Throw**. Set the item to **Failed** with an
   application exception, so that Orchestrator retries it.
5. Remove the **Throw**. The retry writes `Confirmation sent for DOC-…` and no second `Invoice posted`.
   The job log says that the first scope skipped its body.

## Call an API with limits

1. Call `CallApi.xaml` with **Invoke Workflow File**. Pass the connection as `in_Connection` and 200 as
   `in_StatusCode`. Bind `out_Called` and `out_RetryAfter`.
2. Call it twelve times in a loop. The first ten calls write `API called` at once. The job log then shows how long the
   next ones wait.
3. Pass 503 instead. Three attempts fail, and the job log says that the circuit opened. Start more jobs. They do not
   write `API called` until one minute has passed. The same applies to jobs that already waited for a permit.
   `out_Called` is false, and `out_RetryAfter` tells how long to wait.
4. Replace the **Write Line** with **HTTP Request**. Set **Continue on error** to False and **Retry policy type** to
   No retry. Use its status code instead of `in_StatusCode`. The
   [guide](../../docs/resilience.md#combine-with-http-request) explains why.

In a queue process, postpone the item by `out_RetryAfter` when `out_Called` is false.

The [tests](../../tests/Super.Coordination.Activities.Tests/SampleTests.cs) run all files against
a server in memory, including the skipped job, a lost lock, the retried queue item and the open circuit.
