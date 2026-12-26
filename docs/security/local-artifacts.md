# Local file inventory

By default no Super package writes a file. A file appears only after an operator, a workflow or a command asks for it.
This page lists every kind.

| File | What turns it on | Where | Kept by default | How to remove it |
| --- | --- | --- | --- | --- |
| [Flight recordings](#flight-recorder) `super-flight-*.jsonl` | Recorder with the target `File` | Folder of the operator | 7 days, 10 files | Turn it off, then delete the files |
| [Failure snapshots](#failure-snapshots) `super-failure-*.json` | `SUPER_FAILURE_SNAPSHOT=true` | Folder of the operator | 7 days, 10 files | Turn it off, then delete the files |
| [Security events](#security-events) `super-security-*.jsonl` | `SUPER_SIEM_ENABLED=true` with the file as a destination | Folder of the operator | 7 days, 1,000 files | Turn it off, collect the files, then delete them |
| [Windows event log](#windows-event-log) `SuperActivities.evtx` | An administrator registers it and `SUPER_SIEM_EVENT_LOG_ENABLED=true` | Log folder of Windows | Until 64 MB are full | The script with `-Uninstall` |
| [Audit trail](#audit-trail) `super-audit-*.jsonl` | `SUPER_AUDIT_TRAIL_ENABLED=true` | Folder of the operator | Until each destination has it. `sealed` 30 days. | Let the last records leave, then turn it off |
| [Evidence files](#evidence-files) `super-evidence-*.bin` | **Attach Evidence File** while the audit trail is on | `evidence` in the folder of the audit trail | Until each destination has it. `sealed` 30 days. | Let the last files leave, then turn the trail off |
| [AI usage](#ai-usage-of-a-process) `super-ai-usage-*.jsonl` | An AI budget for a process | Local data folder of the Robot account, or folder of the operator | 7 days | Remove the budget, then delete the files |
| [Signed policy](#signed-policy) `super-policy-*.jws` | The operator names a policy | Local data folder of the Robot account, or folder of the operator | 4 copies for each source | Delete the folder at any time |
| [Output of a workflow](#output-of-a-workflow) | A step that writes a file | Path in the step | Forever | Delete it |
| [OAuth tokens](#oauth-token-cache) `oauth-v1.bin` | **Use Windows disk cache** | Profile of the Robot account | Until the token expires and another one is saved | **Clear Token Cache** |
| [Private key](#oauth-token-cache) for mutual TLS | **Mutual TLS** with a PFX file on Windows | Profile of the Robot account | Until the call ends | Super deletes it. After a crash, delete it by hand. |
| [Unsent events](#application-insights-offline-events) `*.blob` | **Allow offline storage** | Profile of the Robot account | 48 hours, 50 MiB | Turn it off, stop the jobs, then delete the folder |
| [OpenTelemetry log](#opentelemetry-diagnostics-log) `*.log` | A file `OTEL_DIAGNOSTICS.json` | Folder named in that file | Forever, fixed size | Delete both files |
| [Metric slots](#metric-slots) `00` to `63` | An address for OpenTelemetry, unless metrics are off | Local data folder of the Robot account | Forever, up to 64 small files | Delete the folder when no job runs |
| [Reports and packages](#command-line-tool) of `super` | The command | Path that you pass | Forever | Delete them |
| [Agent audit files](#agent-audit-files) `super-agent-*.jsonl` | `super guard` | Local data folder of the user, or `--audit` | Forever | Delete them |
| [Schema for Codex](M.Super.CodingAgents.Activities.md#local-files) `super-coding-agent-*` | **Run Coding Agent** with Codex and an output schema | Temporary folder of the Robot account | Until the run ends | The step deletes it. After a crash, delete it by hand. |

An operator is whoever controls the environment of the Robot or the [machine file](../machine-configuration.md).

**Planned.** These files do not exist yet. Their issues will add them to this page.

| File | Issue |
| --- | --- |
| Encrypted queue of events for Robots without a connection | [#97](https://github.com/marius-bughiu/super-activities/issues/97) |
| Screenshots of failures | [#88](https://github.com/marius-bughiu/super-activities/issues/88) |

Super reads but never changes its machine settings file, `project.json`, the packages of the process and the files that you
name in a setting or an activity. Its messages also go to the Robot log. The Robot stores that log and sends it to Orchestrator.

## Flight recorder

The [Diagnostics package](../flight-recorder.md) writes only when recording
is enabled, **File** is a selected target and an unhandled fault, faulted
completion or explicit flush requests publication. Neither ordinary reads nor
the test profile create files. Other targets can have their own storage,
including Robot logs and the [Azure Monitor offline directory](../app-insights-exporter.md).

| Question | Operator guidance |
| --- | --- |
| Location | Specify `Super.Diagnostics.FlightRecorder.Directory` through the [machine file](../machine-configuration.md) or `SUPER_DIAGNOSTICS_FLIGHT_RECORDER_DIRECTORY`. There is no default. Use a dedicated absolute path on a local disk below the filesystem root. |
| Identity | The executor account creates, lists, renames and deletes files. Grant those permissions only on its own directory. Keep all parent directories under trusted control. Separate processes and tenants that need different access or retention. |
| Protection | Plaintext UTF-8. Provision encryption at rest and restrict readers. On Windows files inherit directory permissions. New Unix directories request mode 0700 and temporary files start with mode 0600. Existing directory permissions are unchanged. |
| Contents | One [versioned snapshot](../telemetry/flight-recorder/1.0.0.schema.json) per line, one line per file. Includes IDs, step and file names, states, timing and optionally filtered arguments. Treat as sensitive even with capture off. |
| Names | `super-flight-<UTC timestamp>-<32 lowercase hexadecimal digits>.jsonl`. A temporary file starting with `.super-flight-` is flushed and renamed within the directory. |
| Size | Up to MaxBytes plus one newline per file. The default is 256 KiB plus one byte. Allow room for the incoming file before cleanup. |
| Retention | After publishing a file, delete eligible files older than RetentionDays by timestamp in the name, then keep the newest up to MaxFiles including the current file. Defaults are seven days and ten files. No background cleanup runs. |

Avoid shares, mounted remote volumes, links and reparse points. The writer
rejects common network paths, Windows network drives and directory links.
A path check cannot prevent concurrent changes by another account that has
write access. Use one protected directory per writer. Concurrent writes in
one process are serialized. Separate processes and file-system errors can
leave extra files. A write or cleanup failure can produce `SUPER-D014` and
leave a completed snapshot on disk.

For a fixed expiry deadline, schedule operator cleanup even when no new
reports arrive. To retire a directory, stop the writers and review remaining
snapshots and temporary files, including those left after a crash. Remove
only the intended files and apply the same policy to backups and ticket
attachments. Disabling recording leaves existing files intact.

## Failure snapshots

The [failure snapshot](../failure-snapshot.md) uses the same executor
identity, local path checks, permissions, temporary files, publication
and cleanup procedures as the flight recorder. It has a separate operator
switch and directory. Set `Super.Diagnostics.FailureSnapshot.Enabled` and
`Super.Diagnostics.FailureSnapshot.Directory` in the protected machine file
or the executor environment. Use a separate directory for each trust boundary.

- Each `super-failure-<UTC timestamp>-<random GUID>.json` file contains a
  single UTF-8 object up to 16 MiB. The name carries no job ID. Correlate
  the file name in the Robot log with the job ID inside the report.
- The [schema](../telemetry/failure-snapshot/1.0.0.schema.json) includes
  workflow IDs, activity names, available designer and file identifiers,
  runtime versions, filtered exception causes and an embedded flight recording.
  Exception messages and method names default on. Extra variables and
  screenshot references require separate permission.
- Publication follows unhandled failure, faulted completion or an explicit
  Save Failure Snapshot. The writer prunes only its own naming pattern.
  `MaxFiles` and `RetentionDays` default to ten files and seven days. The two
  limits are independent of flight recorder cleanup.
- Save Failure Snapshot can return the full path and JSON to the workflow.
  Restrict the workflow's logs and persistence store accordingly. The example
  can optionally upload a copy to Orchestrator. Neither this upload nor
  retention of the remote object is managed by the local file writer.

## Security events

The [Security Event Forwarder](../security-events.md) appends records to a file while a job
runs. It uses the same path checks and permissions as the flight recorder.

| Question | Operator guidance |
| --- | --- |
| Location | Set `Super.Siem.File.Directory` in the [machine file](../machine-configuration.md) or `SUPER_SIEM_FILE_DIRECTORY`. There is no default. Workflows and projects cannot set it. Use a dedicated absolute path on a local disk below the filesystem root. |
| Identity | The executor account creates, lists, appends to and deletes files. Give the collector read access. Keep all parent directories under trusted control. |
| Protection | Plaintext UTF-8. On Windows files inherit directory permissions. New Unix directories request mode 0700 and files have mode 0600. Existing directory permissions are unchanged. On Unix a collector needs the same account or root. |
| Contents | One [versioned record](../telemetry/security/1.2.0.md) per line with job, process, machine, user and activity names. Input values and business properties are included only if allowed. An [AI record](../ai-audit-records.md) has no prompt or answer unless the project turns on previews. Treat the files as sensitive. |
| Names | `super-security-<UTC timestamp>-<32 lowercase hexadecimal digits>.jsonl`. A temporary file starting with `.super-security-` exists while a new file is created. |
| Size | A new file starts after 4 MiB, plus at most one batch of records. A record has up to 64 KiB. The defaults allow about 4 GiB in total, so lower MaxFiles on a small disk. |
| Retention | Creating a file triggers cleanup. It deletes files older than RetentionDays by the timestamp in the name and then the oldest ones above MaxFiles. Defaults are seven days and 1,000 files. A file that a job has open is kept and can exceed the limit. No background cleanup runs. |

Several runs and executors can share a directory. Each one writes to its own file. On Unix
the check for open files relies on advisory locks, which other programs can ignore. Use one
directory per trust boundary and avoid shares and remote volumes.

A crash can leave a file without a final record or with an incomplete last line. Later cleanup
treats it like any other file. To retire a directory, turn the forwarder off, wait for running
jobs and let the collector finish. Then delete the files, including temporary ones left by a crash.

### Windows event log

An administrator can also [register an event log](../event-log.md) for the same records. The Windows event
log service writes it, not the executor.

| Question | Operator guidance |
| --- | --- |
| Location | `%SystemRoot%\System32\winevt\Logs\SuperActivities.evtx`. With `-WhenFull Archive`, full logs become `Archive-SuperActivities-*.evtx` files in the same folder. |
| Identity | Signed-in users, services and scheduled tasks can add events. Administrators and **Event Log Readers** can read them. Only administrators can clear the log. By default, everybody who can add events can also add so many that older ones are replaced. |
| Protection | Plaintext in the Windows event log format. The script sets the permissions again on each run. A policy can replace them. |
| Contents | The summary and the record of each run, and of all other events if the operator allows them. Treat an exported copy as sensitive too. |
| Size | 64 MB by default. The script changes it. Archives have no limit, so collect and delete them. |
| Retention | Windows replaces the oldest events when the log is full. There is no limit by age. With `-WhenFull Archive` it keeps all events. |

To retire the log, turn the setting off and wait for running jobs. Then run the script with `-Uninstall`. It
clears the log and removes the registration. Delete the archives and the empty log file yourself. If
Windows still uses the file, restart the machine first.

## Audit trail

The [audit trail](../audit-trail.md) keeps records on disk until its storage has accepted them. The files
use the same path checks and permissions as the flight recorder.

| Question | Operator guidance |
| --- | --- |
| Location | Set `Super.Audit.Trail.Directory` in the [machine file](../machine-configuration.md) or `SUPER_AUDIT_TRAIL_DIRECTORY`. There is no default. Without a container or bucket, signed files go to `sealed` below it. |
| Identity | The executor account creates, reads, appends to and deletes files. Use one directory for each Robot user. |
| Protection | Plaintext UTF-8. On Windows files inherit directory permissions. New Unix directories request mode 0700 and files have mode 0600. Until a checkpoint is signed, this account and administrators can change the records. |
| Contents | [Security records](../telemetry/security/1.2.0.md) with job, process, machine, user and activity names. Inputs are fingerprints unless a rule allows them. Treat the files as sensitive. |
| Names | `super-audit-<UTC timestamp>-<32 lowercase hexadecimal digits>.jsonl`. A temporary file starting with `.super-audit-` exists while a new file is created. |
| Size | A segment closes at about 1 MiB. Waiting files stay below `MaxMegabytes` plus one segment for each running job, 256 MB by default, and there are at most 10,000. |
| Retention | A segment is deleted when every destination has it, and never to make room. `sealed` keeps files for `LocalRetentionDays`, 30 by default, and at most 10,000 of them. |

To retire a directory, let a job run until no `super-audit-` file is left. Then turn the trail off. Files that you delete
before they were sent appear as a missing part of their chain.

## Evidence files

[Attach Evidence File](../audit-evidence.md#files) copies a file of the workflow to a private folder before it sends it.

| Question | Operator guidance |
| --- | --- |
| Location | `evidence` in the directory of the audit trail. Without a container or bucket, the stored file is in `sealed` there. |
| Identity and protection | As for the [audit trail](#audit-trail). The files are not encrypted. |
| Contents | An unchanged copy of the file, which can be a report or a screenshot with personal data. Treat it as sensitive. |
| Names | `super-evidence-<UTC timestamp>-<32 lowercase hexadecimal digits>.bin`. A temporary file starting with `.super-evidence-` exists during a copy. After a crash, a later run deletes it when it is a day old. |
| Size | Up to 4 GiB for each file, and `EvidenceMegabytes` for all waiting ones, 1 GiB by default. There are at most 10,000. |
| Retention | A copy is deleted when every destination has it, and never to make room. `sealed` keeps files for `LocalRetentionDays` after they arrived there and at most 10,000 of them. |

## Agent audit files

[`super guard`](../agent-guard.md#audit-records) adds one record for each decision about a `uip` command of a coding agent.

| Question | Operator guidance |
| --- | --- |
| Location | The folder in `--audit`. Without it, `Super/agent-audit` in the local data folder of the user. |
| Identity | The account that runs the agent creates and appends to the files. **The agent can change or delete them too.** Forward them to a store that it cannot write if you need evidence. |
| Protection | Plaintext UTF-8. On Windows files inherit directory permissions. New Unix directories request mode 0700 and new files have mode 0600. Existing permissions are unchanged. The guard refuses a file that is a link. |
| Contents | One [versioned record](../telemetry/security/1.2.0.md#agent-commands) per line with machine, user, agent, session, folder, Git commit and a `uip` command with hidden values |
| Names | `super-agent-<UTC date>.jsonl` |
| Size | About 1 KiB per record, and up to 8 KiB for a long command. There is no limit per file. |
| Retention | None. Delete old files with your own schedule. |

If a record cannot be written, the guard denies the command.

## AI usage of a process

**M.Super.Governance.Activities** keeps the [AI usage of a process](../ai-usage.md#budgets-of-a-process) in a file for each
day in UTC. It writes files only if a `process` budget is set.

| Question | Operator guidance |
| --- | --- |
| Location | `SuperActivities/AiUsage` under the local application data folder of the executor's account. The operator can set another local folder in `Super.Governance.AiUsageDirectory`. |
| Identity | The executor account creates, reads, appends to and deletes the files. It can also change them, so a budget is no protection against code that runs under this account. |
| Protection | Plaintext UTF-8. On Windows files inherit directory permissions. New Unix directories request mode 0700 and files have mode 0600. |
| Contents | Totals of calls, time, tokens, units and cost, one line for each update. No names of processes, folders, tenants or models. |
| Names | `super-ai-usage-<UTC timestamp>-<32 lowercase hexadecimal digits>.jsonl`. The digits come from a digest of the process name. Somebody who knows the name can recognize the file. |
| Size | One line for each AI call or group of calls. Its length grows with the number of unit and currency codes. There is no limit for a day. |
| Retention | The first file of a day for a process triggers cleanup. It deletes files older than seven days. No background cleanup runs. |

Deleting a file starts the total of that day at zero. A file without a readable total counts as a used up budget instead.

## Signed policy

With an operator's [signed policy](../signed-policy.md), Super caches the last valid copy.

| Question | Operator guidance |
| --- | --- |
| Location | `SuperActivities/Policy/<hash of the source>` in the local application data of the Robot account, or `Super.Policy.CacheDirectory` |
| Protection | The same path checks and permissions as the flight recorder. Super checks the signature again on every read. |
| Contents | The signed policy. It holds no secrets and no data of a job. |
| Names | `super-policy-<UTC timestamp>-<32 lowercase hexadecimal digits>.jws` |
| Size and retention | Up to four files of 256 KiB for each source. A new copy deletes others and keeps the highest version. |

Deleting the folder is safe. The next job reads the policy again. It then cannot notice that somebody put an older version back.

## OAuth token cache

The [HTTP activities](../oauth.md) normally use memory only. **Use Windows
disk cache** explicitly allows storage under the Robot's Windows account.

- The file is `%LOCALAPPDATA%\M.Super.Http.Activities\oauth-v1.bin`.
  The writer uses an encrypted `.bin.tmp` in the same directory and a
  `.bin.lock` file for cross-process file access. It requires a local fixed
  volume, a private directory owned by this user and no reparse points.
  While another program uses one of these files, the activity waits up to five seconds. Other
  requests in this executor that need no disk continue.
- Windows [DPAPI CurrentUser](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope)
  protects the complete index, including token lookup keys, access and
  refresh tokens, scopes and expiration. It does not isolate applications
  running as the same user. Do not copy this folder into projects, backups
  for other users, logs or support bundles.
- Up to 16 entries fit in the file, with a 4 MiB limit. Writes remove
  expired entries first. No background job removes an idle cache.
- **Clear Token Cache** with **Clear Windows disk cache** deletes the token
  file and any stale temporary file. The directory and lock can remain.
  Stop other writers first if the cache must stay empty. Disk errors fail
  the operation and never trigger a plaintext fallback.
- A supplied PFX is read from the operator's path. The activity does not
  install the certificate in a permanent store. On Windows a key that only
  signs client assertions stays in memory. **Mutual TLS** writes a temporary
  [key file](https://learn.microsoft.com/en-us/windows/win32/seccng/key-storage-and-retrieval)
  under `%APPDATA%\Microsoft\Crypto` on each call, including cache hits.
  The activity removes it when it releases the certificate. An executor that
  is stopped before then can leave the file behind. To avoid it, install the
  certificate in the Windows store and select it by thumbprint.

## Application Insights offline events

The [App Insights package](M.Super.AppInsights.Activities.md) writes events to disk only with **Allow offline storage**. Then
Microsoft's exporter stores events that it could not send yet, for example during an outage or at the end of a run.

| Question | Operator guidance |
| --- | --- |
| Location | `Super.Activities/AppInsights/<hash>/<hash>` in the local application data folder of the Robot account. On Windows this is `%LOCALAPPDATA%\Super.Activities\AppInsights`. The place is fixed. Other connection, identity or network settings get another folder. |
| Protection | Readable JSON with the permissions of the profile. Use an encrypted disk. |
| Contents | [Everything that an event holds](M.Super.AppInsights.Activities.md#data), including argument values if capture is on. |
| Size | Up to 50 MiB in each folder. |
| Retention | 48 hours. The exporter checks every two minutes, but only while a job with the same settings runs. Without such a job the files stay. |

To remove the files, turn the setting off, stop the jobs of the account and delete `Super.Activities/AppInsights`. Turning the
setting off does not delete them. [`ReopeningTheSinkReplaysAnEventAfterServiceUnavailable`](../../tests/Super.AppInsights.Activities.Tests/OfflineReplayTests.cs)
shows that a file disappears after it was sent.

## OpenTelemetry diagnostics log

The OpenTelemetry library in the App Insights package can write
[its own log](https://github.com/open-telemetry/opentelemetry-dotnet/blob/core-1.18.0/src/OpenTelemetry/README.md#self-diagnostics). It does so only if
the working folder of the job or the folder of its program contains a file `OTEL_DIAGNOSTICS.json`. No Super package creates this file.

The log goes to the `LogDirectory` in that file. Its name is the program and process ID with the ending `.log`. A test with Super's sender
showed the instrumentation key and technical messages, but no event. The size is fixed and nothing deletes old logs. Delete the log and
`OTEL_DIAGNOSTICS.json` when you have finished.

## Metric slots

A run that sends [metrics](../metrics.md) opens one of up to 64 files `00` to `63` in `SuperActivities/MetricSlots` in the local application
data of the Robot account and locks it. Runs that follow each other use the same file. It [names the source of the metrics](../metrics-identity.md),
so that a backend does not store new series for each job.

A file holds a random number and a time, and no data of a job. Nothing deletes it. You can delete the folder when no job runs. The next run
then looks like a new source. `Super.OpenTelemetry.Metrics=false` turns off the metrics and creates no files.

## Output of a workflow

These steps write a file because the author asks for it. The file has the default permissions of the Robot account and is not encrypted.
No step deletes it later.

| Step | File | Temporary file |
| --- | --- | --- |
| **Write JSON Lines** | The path in the step | `.super-json-<GUID>.tmp` |
| **Create Payment File**, which never replaces a file | The path in the step | `.super-banking-<GUID>.tmp` |
| **Write Parquet**, **Write Avro**, **Write YAML** and the converters | The path in the step | `.super-data-<GUID>.tmp` |
| **Build X12**, **Build EDIFACT**, **Create X12 Acknowledgment** and **Create CONTRL Acknowledgment**, only with **Output path** | The path in the step | `.super-edi-<GUID>.tmp` |
| **Split EDI Interchange**, only with **Output folder**. It never replaces a file. | Files such as `orders-000001.x12` in that folder | None. It writes the parts directly and deletes them if it fails. |
| **Verify Snapshot** | Below `Snapshots` in the project, only with **Update snapshots** in Studio or in a test host without a Robot | `<file>.<GUID>.tmp` |

The temporary file is in the same folder and gets the final name at the end, so a failed step keeps the previous file. A job that is
stopped by force can leave it or the parts of a split behind.

## Command line tool

`super` runs on a build machine or a developer's computer and writes only what the command asks for.

- **Reports.** `super sbom`, `super sarif`, `super diff`, `super digest` and `super provenance check` write to the path in `--output`, and `super deps audit` and `super deps agent-docs` to the ones in `--json` and `--sarif`.
  They never replace an existing file. A report names packages, activities and files, so treat it like the project.
- **Advisories.** `super deps snapshot` writes public data to the new folder that you name: `snapshot.json`, `nuget-advisories.json` and
  `osv-nuget.zip`.
- **Policies.** `super policy sign` writes the signed policy or the bytes for a key service to the path in `--out` or `--signing-input`. It never
  writes the key.
- **Access reports and agent audit files** have their own sections [below](#access-reports) and [above](#agent-audit-files).
- **Scan reports.** `super scan` writes the files that you name for `--json`, `--csv` and `--sarif`. They say where secrets are and which
  versions are old. On Linux and macOS only your account can read them. On Windows choose a private folder.
- **Project files.** `super inject` changes workflows and `project.json` in place. Use `--dry-run` to see the changes first.
- **Packages.** `super sbom` unpacks packages in a temporary folder `super-sbom-*`, `super deps audit` in `super-deps-*` and `super deps agent-docs` in `super-agent-docs-*`. They delete it
  at the end. So does `super scan` with `super-scan-*`, which holds clones, packages and copies of projects. The folder of `super deps audit`
  can have a [copy of the NuGet settings](M.Super.Cli.md#local-files) with the sign-ins in them. With `--cache` the packages stay in the folder that you name.
- **Temporary files.** Names such as `.super-<GUID>.tmp` or `<file>.<GUID>.tmp` exist while a file is written.

There is no automatic cleanup. If the tool is killed, delete the temporary folder and files yourself.

## Access reports

[`super access`](../access-report.md) writes only to the path in `--output`, on the computer of the person who runs
the tool. It creates a new file or folder and never replaces one.

- `super access grants` writes one JSON file with folder paths, account names, roles and asset names.
  It holds no value of an asset.
- `super access usage-report` writes up to five CSV and JSON files with the names of processes, accounts, hosts,
  databases and shares. They show how the robots work, so restrict their readers.
- A temporary file or folder whose name starts with `.` and ends with `.tmp` lies next to the output while the
  command writes. A process that is killed can leave it behind.
- The tool deletes no report. Apply the retention of your access reviews.
