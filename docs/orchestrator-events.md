# Forward audit and job events from Orchestrator

**Forward Orchestrator Events** in `M.Super.Siem.Activities` sends new entries of the audit and the start and end of jobs
to the [security destinations](security-events.md#choose-the-destinations) of a Robot machine. An asset remembers how far
it got. **Read Orchestrator Audit Events** and **Read Job Events** return the same events to a workflow and send nothing.

Start with the [Super Audit Forwarder](../samples/super-audit-forwarder/README.md), a process for a time trigger.

**Verification status.** The tests use a model of Orchestrator, written from UiPath's documentation, and
[published example answers](../tests/Super.Siem.Activities.Tests/Contracts/README.md). No request went to a live
tenant. Run the [live checks](robot-compatibility.md#verify-the-orchestrator-forwarder) before you rely on it.

## When Data Export is the better choice

[Data Export](https://docs.uipath.com/automation-cloud/automation-cloud/latest/admin-guide/data-export) of Automation Cloud
sends audit logs and Orchestrator events to Azure Event Hub or Amazon SQS. UiPath runs it, so it needs no Robot, no
credential on a machine and no request from the limits below. Use it if your organization has it.

Use the forwarder

- on standalone Orchestrator or another deployment without Data Export,
- for a tenant without Insights, which Data Export requires,
- if neither Event Hub nor SQS is allowed,
- or if you also need the audit of the organization in the same format as the other security events.

## Sources

| Source | List in Orchestrator | Identity | Deployments |
| --- | --- | --- | --- |
| Tenant audit | `GET /odata/AuditLogs` | Robot or external application | All |
| Jobs of a folder | `GET /odata/Jobs` | Robot or external application | All |
| Organization audit | [`GET /audit_/api/auditlogs`](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/get-audit-logs) | External application | All |
| Organization audit (new audit pages) | `GET /orgaudit_/api/query/events` | External application | Automation Cloud, if your organization has the new audit pages |

Use one step and one checkpoint asset for each source, and for jobs also for each folder. Subfolders are not included.

The activity never calls an export endpoint. Orchestrator allows [100 exports a day](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/rate-limits),
and people need them too.

## Permissions

The identity can read who did what in the whole tenant. Give it a folder of its own, where only administrators can
start processes, change assets or connect a Robot. Create a separate Robot account or application for it and assign no
other role.

| For | Where | [Permission](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/permissions-per-endpoint) |
| --- | --- | --- |
| Tenant audit | Tenant | Audit: View |
| Job events | Folder with the jobs | Jobs: View |
| Checkpoint | Folder of the forwarder | Assets: View and Assets: Edit |

The activity changes only the asset that you name. Create it yourself, so the identity never needs Assets: Create.

### With the Robot

Leave **Orchestrator URL** empty and set **Scope**, for example to `OR.Audit.Read OR.Assets` for the tenant audit or
`OR.Jobs.Read OR.Assets` for jobs. Use **Checkpoint Scope** if the checkpoint needs another one. Which scopes a Robot
grants is not documented and [has not been checked](robot-compatibility.md#verify-the-orchestrator-forwarder). If it
refuses, use an external application.

### With an external application

1. Register a [confidential application](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/accessing-uipath-resources-using-external-applications).
2. Assign it to the tenant and the folders with the permissions above. The activity then requests `OR.Default`, which
   gives exactly these. For a deployment without `OR.Default`, set **Scope** to the scope of the application, such as `OR.Audit.Read`,
   and let the Robot keep the checkpoint with **Checkpoint Scope**.
3. Set **Orchestrator URL** to the address of the tenant, such as `https://cloud.uipath.com/acme/ops/orchestrator_` or
   `https://orchestrator.example.com`.
4. Supply `Super.Orchestrator.ClientId` and `Super.Orchestrator.ClientSecret` as the
   [Orchestrator guide](orchestrator.md#choose-a-separate-identity-explicitly) describes. Keep the secret in an asset.

### Organization audit

Give the application the application scope `PM.Audit.Read` and nothing else in Platform Management. The scope allows reading
only. A Robot token cannot read this audit. The checkpoint still needs its asset permissions, with the same application
or with the Robot and **Checkpoint Scope**.

On a standalone installation, also set **Organization** to its name or ID. The published text and the published example disagree
about the path there. The activity uses `/{name}/audit_/api/auditlogs` for a name and `/audit_/api/auditlogs/{id}` for an ID.
Try the other form if one returns HTTP 404.

## Events

| Event | When | Outcome |
| --- | --- | --- |
| `orchestrator.audit` | An action in the tenant | `Reported` |
| `orchestrator.organization_audit` | An action in the organization | `Reported`. With the new audit pages `Closed` or `Faulted` |
| `job.created` | The job was created | `Reported` |
| `job.started` | The job started | `Started` |
| `job.completed` | The job ended with the state Successful | `Closed` |
| `job.faulted` | The job ended with the state Faulted | `Faulted` |
| `job.stopped` | The job ended with the state Stopped | `Canceled` |

The [record format](telemetry/security/1.2.0.md#orchestrator-events) lists the fields. `security.time` is the time that
Orchestrator reports. Compare the job key of these events with the `run.started` events of the
[Security Event Forwarder](security-events.md) to find jobs that ran without it. The
[detection rules](../detections/README.md#jobs-without-security-events) have a query for this.

- A job changes after it was created. Each of its events belongs to the time window with its own time, whatever the job
  looks like when it is read. That is why each one is found once.
- Suspended and Resumed are not final states. An end time in such a state has no event. If Orchestrator changes the start time
  when a job resumes, there is another `job.started`.
- The state is only in the last event. It belongs to the time of the reading.

### Personal data that leaves Orchestrator

An audit names persons on purpose. Agree on the receivers, the purpose and the retention with your data protection officer
or works council before you turn this on.

- Tenant audit: the user name, a sentence about the action, and the name and ID of the changed object. The sentence usually
  repeats the user name and can contain names from your processes.
- Organization audit: the same and the email address. The new audit pages also report the IP address.
- Jobs: the names of the process, machine and folder, and what started the job. No user name.

The user name, email and IP address are not masked, also if the [redaction policy](redaction-policy.md) masks such values
elsewhere. Without them an audit has no use. The policy applies to all other texts.

The activity never requests the input and output arguments of a job, its error text or the parameters of an audited call. It asks
for a fixed list of fields with `$select`.

**Include Raw Record** adds the record as Orchestrator reports it to `orchestrator.raw`. It is off by default. The
redaction policy applies, and fields whose names end in `Arguments` are removed. The raw record of the organization audit
holds the details of the change. For the other sources it has the same fields that the activity reads anyway. A raw record above 4,096
characters is left out, and `orchestrator.raw_omitted` is true.

## The checkpoint

Create a **Text** asset with one value for all robots and the value `{}`. The activity stores the end of the last window and the
IDs of the events in the overlap. No names are stored. Set the value to `{}` to start again.

1. The activity asks the server for its time. The clock of the Robot machine plays no role. The run ends one minute before
   that time, because a record can appear a moment after its own time.
2. It reads from the checkpoint minus **Overlap Minutes** and leaves out the events that the last run sent.
3. It sends up to 256 events at a time and waits until every destination has confirmed them.
4. When all events of a window are confirmed, it changes the asset.

If a job is stopped, a destination refuses an event or a request fails, the asset keeps its old value. The next run sends the
events again. This is at-least-once delivery: **nothing is lost, but an event can arrive twice**, within the
[limits below](#limits-of-the-checkpoint). An event has the same
`security.id` in every run, so a receiver can remove duplicates, for example with `dedup` in Splunk.

A destination takes part if it is turned on, works and receives all events. The Windows event log and standard output take only runs
and tests by default. Set their `AllEvents` setting to include them. Extensions behind `RegisteredSinks` cannot confirm and
get no Orchestrator events. Without a destination nothing is read, and **Completed** is false.

What a confirmation means depends on the destination. A file is flushed to disk. Splunk has accepted the request, or indexed the events
if you [ask for acknowledgements](splunk.md#ask-for-acknowledgements). Azure Monitor has taken the request for Microsoft Sentinel. It writes the rows later and
[does not report a row that it drops](sentinel.md#fields-and-events-that-azure-drops).
A syslog receiver [has read the messages](syslog.md#what-syslog-does-not-tell) and can still lose them. If a destination is turned on later, it does not get older events.

### Limits of the checkpoint

- **Late records.** A record that Orchestrator stores later than the overlap plus one minute after its time is missed. The default overlap is 10
  minutes. An offline Robot can report the end of a job much later. We do not know which end time Orchestrator then
  stores. Use a longer overlap, up to 1,440 minutes, if your Robots lose their connection.
- **10,000 IDs.** The asset remembers up to 10,000 events of the overlap, which keeps it below 300 KB. If there are more,
  `SUPER-D042` appears, and the next run sends the oldest of them again with the same `security.id`. Nothing is lost.
- **A longer overlap.** After you raise **Overlap Minutes**, the next run sends the added minutes again.
- **Two jobs with one checkpoint.** Orchestrator cannot compare and change an asset in one request. If two jobs overlap, events can
  arrive twice, but none is lost, because each job writes only a position that it has reached itself. The activity reports `SUPER-D041` if it
  notices the other job. To prevent it, give the folder one unattended runtime, so that a second job waits.
- **A wrong clock of the server.** If the clock is ahead during a run, the checkpoint gets a time in the future. Later runs read
  nothing, report `SUPER-D041` and set **Completed** to false until the real time has passed the checkpoint. Then they work again, but
  if the clock was ahead by more than the overlap, events are missing. If the next run starts only after that time, nothing
  reports the gap. To close it, set the checkpoint to `{}` and **Start** to a time before the wrong run. Events that were
  already sent arrive again with the same `security.id`.
- **An edited checkpoint.** Whoever can change the asset can make the forwarder skip events. A time in the future is reported as above.
  An earlier one looks like the position of a normal run. Keep the folder closed to others.
- **Equal records.** The older organization audit has no record ID. The activity uses the whole text and the time, so two
  records that are equal in everything count as one.
- **Many entries with one time.** The older organization audit has no fixed order for entries with exactly the same time. If they fill more
  than one page, the activity reads them up to ten times and compares the number of different entries with their places in the list. If one is still
  missing, the step fails with the time in the message, and the checkpoint stays. This also happens if more than 100 of them are equal in
  everything. To continue, set the checkpoint to `{}` and **Start** to the next second. Look up the entries of the
  second before in Orchestrator. Events that were already sent after **Start** arrive again.
- **History.** Orchestrator keeps the tenant audit for [at least six months](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-audit)
  before it archives it. **Start** sets where the first run begins. The default is one day ago.

## Paging, rate limits and costs

Orchestrator pages by position. If a record arrives or disappears between two requests, all others move. Each page therefore starts
with the last record of the page before, or for the older organization audit with the last two times. If it does not match, the window is
read again, up to five times. A test inserts and removes records between two pages.

A page has up to 100 records, the maximum of Orchestrator, or 200 for the new audit pages. A window with more than 5,000 records is
sent in parts, and the checkpoint moves after each part. If a job is stopped during a long backlog, the next one continues after the
last complete part. Only a single second with more than 5,000 records makes a larger part.

- For the tenant audit, jobs and the new audit pages, the activity halves the period until it fits. The new audit pages do not
  report how many records there are, so each attempt that is too large costs up to 26 requests.
- The older organization audit cannot filter by time and starts with the newest entry. The activity first reads back to the checkpoint,
  keeps these entries in memory and then sends them in parts. If the job is stopped while it still reads, the next run reads from
  the beginning. **Read Orchestrator Audit Events** reads back again for each part.

| Run | Requests without the token |
| --- | --- |
| Nothing new | 3: the server time, the checkpoint and one page |
| Up to 100 records | 5: also reading and changing the checkpoint |
| 1,000 records | 15 |

With a trigger every 15 minutes this is about 500 requests a day for each source. Changing the asset can itself create an entry in the
tenant audit, so a forwarder of this audit may find at least its own change in every run. With the older organization audit, a **Start**
long ago costs one request for every 100 entries since then before the first event is sent.

Automation Cloud allows [100 requests a minute](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/rate-limits) for
the job list of a tenant and more for UiPath's own activities. Whether a Robot token counts as such has not been checked. On HTTP 429
the activity waits as long as `Retry-After` says and continues, up to three times for each request. A wait above two minutes fails the step, and the next
run continues from the checkpoint.

## If events are missing

| Sign | Meaning | What to do |
| --- | --- | --- |
| `SUPER-D040`, nothing was read | No destination can confirm events | Put **Super Initialize** first. Check `SUPER_SIEM_ENABLED` and the [settings](security-events.md#settings). |
| `SUPER-D040`, a destination did not confirm | At least one destination failed | Look for its own message, such as `SUPER-D009`. The next run repeats the events. |
| `SUPER-D041`, another job changed the checkpoint | Two jobs ran at the same time | Allow one job at a time. |
| `SUPER-D041`, the checkpoint is later than the time of Orchestrator | The clock of the server was wrong, or somebody edited the asset | Correct the cause and [close the gap](#limits-of-the-checkpoint). |
| `SUPER-D042` | More than 10,000 events in the overlap | Use a shorter overlap. |
| The step fails with HTTP 403 | A permission or scope is missing | Compare the [permissions](#permissions). |
| `The checkpoint asset holds a text that is not a checkpoint` | Wrong asset, or somebody edited it | Correct the name or set the value to `{}`. |
| `The checkpoint asset belongs to another source` | Two steps share an asset, or the address changed | Use one asset for each source and folder. |
| `More than one page of the organization audit has the time` | Orchestrator did not show every entry of this time | Follow the [steps](#limits-of-the-checkpoint). |
| `The records changed while they were read` | The list changed during all five attempts | Run it again, or read more often. |

The step never fails because a destination is down. Check **Completed** and fail the job, as the
[sample](../samples/super-audit-forwarder/README.md) does, so that an alert can report it.
