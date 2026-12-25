# Run a step once

A job posts an invoice and then fails. Orchestrator retries the queue item, and the next job posts
the invoice again. **Run Once** remembers finished steps by a key that you choose and skips
their body in every later job. It belongs to
[M.Super.Coordination.Activities](../src/Super.Coordination.Activities/README.md) and works in
Windows and cross-platform projects without Super Initialize.

| Activity | Use it to |
| --- | --- |
| **Run Once** | Run the steps in its body unless a job has finished them before. |
| **Was Step Done** | Ask whether a step is finished, for example before a long preparation. |
| **Mark Step Done** | Record a step that does not fit in one scope. |
| **Clear Idempotency Key** | Forget a finished step, so that it can run again. |

The [backend tests](../tests/Super.Coordination.Activities.Tests/BackendTests.cs) let several
processes compete for the same keys on SQL Server, PostgreSQL, Redis and Valkey. Runs on a licensed
Robot are [still open](robot-compatibility.md#check-the-coordination-activities).

## Know what it guarantees

| What happens | Result for the key |
| --- | --- |
| The body ends without an error | Done. Later jobs skip the body until **Retention** ends. |
| The body fails or is canceled | Free. The next job can run the body at once. |
| Two jobs ask at the same time | One runs the body. The other waits up to **Wait timeout**, then throws `StepInProgressException`. When the first one succeeds during the wait, the second one skips its body. |
| The job is killed or its machine fails | Free after **Lease duration**, 30 seconds by default. A waiting job then takes over. |
| The body takes longer than **Lease duration** | Nothing changes. The scope renews its claim while the body runs. |
| The job loses its claim, for example without a network | The scope cancels the body and throws `LeaseLostException`, as [Lock Scope does](coordination.md#a-job-can-lose-its-lock). Another job may run the body. |
| A blocking step ends after its claim has expired, before the scope could cancel it | Done if no other job has the step by then. Otherwise the scope throws `LeaseLostException`. |

### A step can still run twice

**Run Once does not give you exactly once.** The side effect and the note about it happen in
two systems. When the job ends between them, for example by a crash right after the posting, the
key stays free and the next job posts again. A body that fails after its side effect has the
same result.

- Keep the body small. Put one side effect into each scope, as its last step.
- **Send the same key to the target system** if it accepts one. It can then refuse the second
  request even after such a crash. Many HTTP APIs read it from an `Idempotency-Key` header, which an
  [IETF draft](https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/)
  describes. [Stripe](https://docs.stripe.com/api/idempotent_requests) keeps such keys for at least
  24 hours, so this does not replace a longer **Retention**.
- Otherwise look for the result in the target system before you repeat an expensive step.

When the body is done but the server does not answer, the scope repeats its note until the claim
would end. If that fails too, the job continues and writes an error to its log. A failed job would
be retried, and that would repeat the step for sure. If you cancel the job during these attempts, it
waits two more seconds and tries on in the background until its process ends.

## Choose the key

The key consists of the business object and the name of the step, such as `INV-4711/post`. A
good key has four properties.

- **It is the same in every attempt.** Do not use the time, a row number, a new GUID or the job ID.
- **It is different for every wanted side effect.** Two scopes with the same key are the same
  step, also in different workflows. Add the name of the step, and the version of the document
  if a changed one must be posted again. Run Once does not compare the data behind the key.
- **None of its parts is empty.** Without a number `INV-4711/post` becomes `/post`. All invoices without a
  number would then share one step, and only the first one would be posted.
- **It contains no secret and little personal data.** Only a hash leaves the job. But somebody who
  knows how your keys look can calculate the hash of a guess and compare it.

**Key scope** decides which jobs share the key.

| Key scope | The key is shared by | Use it when |
| --- | --- | --- |
| **Global** (default) | All jobs that use this server and database | The key names a business object by itself. |
| **Queue item** | All jobs with the same **Queue item** text | The key is only a queue name and a step, such as `Invoices/post`. |
| **Job** | One job | A loop or a **Retry Scope** in the job must not repeat a step. |

**Queue item** needs a text that a retry does not change. Bind it to `transactionItem.Reference` and put the
queue name into **Key**, for example `"Invoices/post"`. Two queues can contain the same reference.

- Orchestrator [creates a new item for every retry](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-queues-in-orchestrator).
  The ID of the item is therefore no key. The API also has `UniqueKey`, which changes with each
  retry, and `Key`, which stays that of the first item. We have not checked which of them
  the activities show as `ItemKey`.
- Items without a reference would all share one step. An empty **Queue item** is therefore an error, and the
  body does not run. Keep the queue name out of it, because `"Invoices/"` plus an empty reference
  is not empty.
- [Enforce unique references](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-queues-in-orchestrator)
  on the queue stops a second item for the same object. It does not count retried and deleted
  items, so it does not replace Run Once.

**Job** uses the job ID that the Robot reports. In a job with another ID the
step runs again. We expect that for a retried queue item and a restarted job, but have not checked it
on a Robot. The same applies to our expectation that a suspended job keeps its ID.

## Prepare the server

SQL Server, PostgreSQL and Redis can remember steps. All jobs need the same server, and with
the first two the same database. Azure Blob is not supported. It would need several requests
for each change and does not delete old entries.

For **SQL Server** and **PostgreSQL** an administrator creates the table once. [Rate limits and circuits](resilience.md)
and locks in PostgreSQL use the same table.

1. Take `sqlserver.sql` or `postgresql.sql` from the folder `content/schema` of the package or
   [from this repository](../src/Super.Coordination.Activities/Schema).
2. Run it in the database that the connection string names. It creates the schema `super`, the
   table `coordination` and the role `super_coordination`. It is safe to run it again.
3. Add the login of the robots to the role. The role can read and change this table only.
   The activities never create a table, so the robots need no such permission.
4. Schedule the cleanup statement at the end of the script, for example once a day. Expired rows
   have no effect, but they take up space and can still contain [outputs](#return-values-of-a-finished-step).
5. Add the [driver](coordination.md#sql-server) to your project.

**Redis** needs no preparation and deletes expired keys itself. Read
[its settings](coordination.md#redis-or-valkey) first. A server that evicts keys, loses data in a
restart or fails over too early forgets finished steps, and they run again. Prefer a database
for steps that must not be repeated, such as payments. A restored backup of any server also
forgets the steps that were finished after it.

## Protect a side effect

1. Read the connection string from a Credential asset [as for a lock](coordination.md#protect-a-step).
2. Add **Run Once**. Set **Key**, and **Key scope** if you need it. Select **Provider** and bind
   **Connection string**.
3. Move the steps with the side effect into **Body**.
4. Set **Retention** longer than the time in which the same work can come back. It is 30 days by
   default and can be one minute to 3650 days. It starts when the step ends.
5. Bind **Skipped** if later steps must know whether the body ran.

The other settings work like those of [Lock Scope](coordination.md). For steps **Lease duration**
applies to SQL Server as well, from 5 seconds to one hour. A job cannot be suspended in the body.
A Run Once scope inside another one with the same key fails, because it would wait for itself.

[PostQueueItem.xaml](../samples/coordination/PostQueueItem.xaml) processes a queue item with two
steps. A test lets the second one fail, runs the item again and checks that the first one is skipped.

## Return values of a finished step

A skipped body produces no values, but later steps may need them, such as a document number.

1. Create a variable of the type `Dictionary(Of String, Object)` with a new dictionary as default.
2. Bind it to **Outputs** and fill it in the body.
3. Read it after the scope. A skipped scope returns what the first job stored. Without stored
   values the dictionary is empty, and the log says so.

Nothing is stored unless you bind **Outputs**.

- The types are String, Boolean, Int32, Int64, Double, Decimal, DateTime and DateTimeOffset, and
  they come back exactly. Convert other data to JSON text.
- All values together may take 16 KB with their names and types. A quote or backslash counts as two
  characters and a letter such as `ü` as six. JSON text with many quotes fits up to about 12 KB.
- `SecureString`, credentials and other types are refused, and so are names that contain `password`,
  `pwd`, `secret`, `token`, `credential`, `authorization`, `cookie`, or `key` after `api`, `private`,
  `access`, `shared`, `signing` or `encryption`. Spaces and punctuation in a name do not matter.
- If the project uses `M.Super.Extensions`, the names from **Project Settings → Super Extensions → More
  sensitive names** are refused too. Values for this setting from an asset or the machine file do not count.
- **The rest of the [redaction policy](redaction-policy.md) does not apply.** Its rules would change values, but
  outputs come back exactly. Super does not search them for card numbers or tokens, and accepts other
  names with `key`, such as `InvoiceKey`. It cannot recognize a secret in an ordinary string with another name.
- A refused value throws `StepOutputException`. The step still counts as done, because its side
  effect has happened. If the server cannot record that either, the job continues with one error in its log.

**The server stores these values as readable text until the row is deleted.** They can be personal
data. Store an ID instead of a name or an address, keep **Retention** short and limit who can read the
table or the Redis keys. The values never appear in the job log, in errors or in telemetry.

## Work without a scope

Use the other activities when the parts of a step are in different places.

- **Was Step Done** claims nothing. Two jobs can both get False and do the work twice. Use it alone
  only when no other job can work on the same key, as with one queue item.
- **Mark Step Done** records the step after the work. The first record stays. If there was one
  already, **Already done** is True. It throws `StepInProgressException` while a Run Once scope of
  another job works on the key.
- **Clear Idempotency Key** lets a step run again, for example after a posting was reversed. It does
  not touch a step that a job is working on and throws the same exception.

All four activities find the same step only if the key, its scope, the server and the database are equal.

## Read the job log and telemetry

```text
[Super.Coordination.Activities] Run Once skipped its body, because step 37dd8c22d8c2 is already done.
[Super.Coordination.Activities] Run Once waits up to 300 s for step 37dd8c22d8c2.
[Super.Coordination.Activities] Run Once finished step 37dd8c22d8c2 but could not record that. Redis did not answer in time. The step can run again if this job is repeated.
```

The [signals of the locks](coordination.md#read-the-job-log-and-telemetry) also cover Run Once. The
tag `coordination.primitive` is `step`, and `coordination.outcome` is `done` for a skipped body.

## Find a step on the server

The server stores `super:step:` and the SHA-256 hash of the scope, the length and text of its
owner, and the key. The owner is empty for **Global**, the text of **Queue item** or the job ID in
lower case without hyphens. This PowerShell command calculates the hash. The log shows its first
12 characters.

```powershell
$name = 'global:0::INV-4711/post'   # or 'queue_item:8:INV-4711:Invoices/post'
(Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($name)))).Hash.ToLower()
```

In a database look for the text in the column `resource_key` of `super.coordination`. The column
`done` tells a finished step from a claim. In Redis read the key with `HGETALL`.

## Solve problems

| Message | What to do |
| --- | --- |
| `because another job is working on it` | Raise **Wait timeout** if the body takes long. After a crash the key is busy for up to **Lease duration**. |
| `The table super.coordination is missing` | [Run the script](#prepare-the-server) in the database that the connection string names. |
| `(error 229)` with SQL Server or `(error 42501)` with PostgreSQL | The login is not in the role `super_coordination`. |
| `needs a queue item` | The item has no reference. Add items with one, or bind another text that a retry keeps. |
| `The Robot did not report a job ID` | Use another **Key scope**, for example in a debug run. |
| `The output … has the type …` | Convert the value to text. The step is done, so read the value from the target system. |
| `has the name of a secret` | Rename the output if it is none. Read real secrets again from their asset. The step is done. |
| `The stored outputs cannot be read` | Another program or a newer package version wrote them. Update the package. |

See [coordination between robots](coordination.md#solve-problems) for connection errors and
[how the stores work](coordination-stores.md#how-a-step-is-remembered) for the protocol.
