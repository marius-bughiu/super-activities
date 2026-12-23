# Share a ledger between robots

Two Visual Basic workflows show the [coordination activities](../../docs/coordination.md).
Both only write text, so you can run them before you add your own steps.

| Workflow | What it shows |
| --- | --- |
| [PostInvoices.xaml](PostInvoices.xaml) | **Ensure Single Instance** skips the job while another one of the same process runs. Inside, **Semaphore Scope** admits two jobs to the OCR steps and **Lock Scope** protects the ledger. |
| [CloseMonth.xaml](CloseMonth.xaml) | **Acquire Lock** and **Release Lock** keep the same ledger locked across several steps. The workflow checks the lock again before the last one. |

## Set up a test process

1. Create a Visual Basic project for Windows or cross-platform. Install
   `M.Super.Coordination.Activities` and `UiPath.System.Activities`, and copy both files into it.
2. The files use Redis. For another server change **Provider** in all activities. SQL Server
   also needs [a driver](../../docs/coordination.md#sql-server).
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

The [tests](../../tests/Super.Coordination.Activities.Tests/SampleTests.cs) run both files against
a server in memory, including the skipped job and a lost lock.
