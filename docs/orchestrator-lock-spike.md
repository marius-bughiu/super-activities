# Spike · Locks with Orchestrator alone

**Decided 2026-12-23 for [COO-01](https://github.com/marius-bughiu/super-activities/issues/69).
Do not ship such a lock.** The answer comes from UiPath's documentation. No Orchestrator tenant
was available, so nothing on this page has been tried on one.

## Question

[Locks between robots](coordination.md) need SQL Server, PostgreSQL, Redis or Azure Storage. Every
unattended robot already has Orchestrator. Can jobs exclude each other with that alone?

## The best candidate

A queue can refuse a second item with the same reference. This is the only documented way to
create something in Orchestrator only if it does not exist yet.

1. Create a queue for locks with **Enforce unique references** and without automatic retries.
   No process may take items from it.
2. To acquire a lock, add an item. Its reference is the hash of the resource name. The
   [error 1016](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/response-codes)
   `DuplicateReference` means that another job has the lock.
3. To release the lock, delete the item. References are unique among
   [all items except deleted and retried ones](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions),
   so an item that was only completed would block the name.
4. A semaphore uses one reference per holder.

## What is missing

- **An end after a crash.** Nobody deletes the item of a job that was killed. New items stay
  until the [retention policy](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/queue-item-retention-policy)
  removes them. That is after 30 days by default in a new queue. A custom policy starts at 180
  days for uncompleted items. The references stay reserved after that.
  An item in progress becomes [Abandoned after about 24 hours](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/queue-item-statuses).
  That is neither a deletion nor a retry, so the reference stays reserved.
- **A sign that the lock is lost.** A job has to read its item again and again to notice that
  somebody deleted it.
- **A clear answer.** [Add Queue Item](https://docs.uipath.com/activities/other/latest/workflow/add-queue-item)
  repeats a request after a temporary error. If the first one had arrived, the second one
  meets the job's own item and reports a duplicate.
- **A promise for parallel requests.** The documentation does not say that two requests at the
  same moment are safe. One user got the duplicate error
  [for an item that was not visible](https://forum.uipath.com/t/error-creating-queue-transaction-with-unique-refernce/5717167).
- **A narrow permission.** Every robot needs the right to
  [delete queue items](https://docs.uipath.com/activities/other/latest/workflow/delete-queue-items)
  in the folder, which includes the items of other queues there.
- **The same behavior everywhere.** Automation Cloud can delete items in progress. Standalone
  versions up to 2026.10 skip them without an error.

A cleanup process does not solve the first point. It has to guess whether the holder is alive.
The [job states](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/job-states)
do not describe a machine that disappeared. A robot counts as
[unresponsive after two minutes](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/robot-statuses)
without contact, although its job may still run.

## Other ideas

| Idea | Why it is not enough |
| --- | --- |
| An asset as a flag | [Set Asset](https://docs.uipath.com/activities/other/latest/workflow/set-asset) replaces the value without a condition. Two jobs can both read "free" and then both write "taken". |
| Look for other running jobs | Two jobs that start together can both see each other or both miss each other. |
| The [`RowVersion`](https://docs.uipath.com/orchestrator/standalone/2025.10/api-guide/transactions-requests) of a queue item | It changes with every update, but the documentation does not say that an update with an old version is refused. |
| A file in a storage bucket | No documented way to create it only if it is missing. |
| The limit of a queue trigger | Works for [jobs from one trigger](coordination.md#run-one-job-of-a-process) and needs no activity. |

## Decision

Ship no activity for it. After one crash the resource would stay blocked until somebody finds
and deletes the item, and nobody would be told. [Choose a server](coordination.md#choose-a-server)
instead.

Look at this again when UiPath documents an expiry for queue items, a conditional update for
assets or queue items, or a lock of its own. Test on Automation Cloud and on a standalone
version before any code is written.

1. Add an item with the same reference from two robots at the same moment, a few thousand
   times. Exactly one request may succeed each time.
2. Delete the item and add it again at once.
3. Kill the robot between both steps and note how long the reference stays reserved.
4. Drop the answer of a successful request and watch what the retry reports.
5. Update one item twice with the same `RowVersion`. The second update must fail.
