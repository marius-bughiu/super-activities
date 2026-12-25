# Write security events to the Windows event log

A security product such as Microsoft Defender sees which process started a program. For a program
that a UiPath job started, this is the executor of the Robot. The alert does not say which job was
responsible. With this option each job writes its start and end to a Windows event log. The
events contain the job ID together with the process ID and creation time of the executor. A query
can then [find the programs that a job started](#find-the-programs-that-a-job-started).

The events come from the [Security Event Forwarder](security-events.md) in
`M.Super.Siem.Activities` and use its [record format](telemetry/security/1.2.0.md). On Linux
the forwarder can [write to standard output](#write-to-standard-output-on-linux).

## Set up a robot machine

An administrator registers the event log once on each machine. A job never does that and never
asks for administrator rights.

1. Download the package `M.Super.Siem.Activities` from its GitHub release and
   [verify it](../SECURITY.md#verify-a-release). It contains the script
   `tools/Register-SuperEventLog.ps1`. The script itself is not signed, but the attestation of the
   release covers the whole package. For a copy from NuGet.org, the steps trace only the DLLs back to
   the build. Do not take the script from the package folder of a robot user either, who could have
   changed it.
2. Open Windows PowerShell as an administrator. Unpack the package and run the script.

   ```powershell
   Copy-Item .\M.Super.Siem.Activities.1.0.0.nupkg .\siem.zip
   Expand-Archive .\siem.zip .\siem
   powershell -ExecutionPolicy Bypass -File .\siem\tools\Register-SuperEventLog.ps1
   ```

3. Set these variables in the environment of the Robot and restart it. You can use the
   protected [machine file](machine-configuration.md) instead.

   ```text
   SUPER_SIEM_ENABLED=true
   SUPER_SIEM_EVENT_LOG_ENABLED=true
   SUPER_SIEM_FILE_DIRECTORY=C:\ProgramData\SuperActivities\Security
   ```

   The folder is optional and must be [private](security/local-artifacts.md#security-events).
   Its files keep the records if the event log is missing or full.
4. In the workflow, put **Super Initialize** first. Under **Additional events**, select
   **Run lifecycle** and **Activity faults**.
5. Run a job with **Test Security Sink**. **Delivered** is true when Windows and every other
   destination accepted the event. Then look at the newest events as an administrator.

   ```powershell
   Get-WinEvent -LogName SuperActivities -MaxEvents 5 | Format-List TimeCreated, Id, Message
   ```

### Options of the script

| Option | Default | Meaning |
| --- | --- | --- |
| `-MaximumSizeMB` | `64` | Size of the full log, 1 to 4095 |
| `-WhenFull` | `Overwrite` | `Overwrite` replaces the oldest events. `Archive` saves the full log as a file and starts an empty one. Windows never deletes these files. |
| `-Uninstall` | | Remove the log with all of its events. Add `-Force` to skip the question. |

Run the script again to change the size or the behavior of a full log. The events stay. An option
that you leave out gets its default again. An event needs roughly 4 KB, so 64 MB hold the start
and end of about 8,000 runs.

The script also sets who can use the log. A job runs without administrator rights, so every
signed-in user can add events. Only administrators and members of the local group **Event
Log Readers** can read them. Without this rule, Windows would let
[every signed-in user](https://learn.microsoft.com/en-us/windows/win32/eventlog/eventlog-key)
read the log.

## Events

The log is named `SuperActivities` and the source `M.Super.Siem`.

| ID | Event | Level | Written |
| --- | --- | --- | --- |
| 100 | `run.started` | Information | Always |
| 101 | `run.completed` | Information | Always, for the outcomes `Closed` and `Canceled` |
| 102 | `run.faulted` | Error | Always, for the outcome `Faulted` |
| 103 | `run.completed` | Error | Always, for the outcomes `Aborted` and `Terminated` |
| 110 | `credential.read` | Information | With all events |
| 111 | `asset.read` | Information | With all events |
| 112 | `secret.read` | Information | With all events |
| 120 | `http.request` | Information | With all events |
| 121 | `mail.send` | Information | With all events |
| 130 | `file.write` | Information | With all events |
| 131 | `file.move` | Information | With all events |
| 132 | `file.delete` | Information | With all events |
| 140 | `process.start` | Information | With all events |
| 141 | `code.invoke` | Information | With all events |
| 142 | `powershell.invoke` | Information | With all events |
| 143 | `python.invoke` | Information | With all events |
| 150 | `database.execute` | Information | With all events |
| 160 | `ui.target` | Information | With all events |
| 170 | `ai.invoke` | Information | With all events |
| 171 | `mcp.invoke` | Information | With all events |
| 172 | `ai.call` | Information | With all events |
| 190 | `ai.budget` | Information | With all events |
| 191 | `ai.usage` | Information | With all events |
| 200 | `business` | Information | With all events |
| 201 | `test` | Information | Always |
| 202 | `policy.rejected` | Error | Always |
| 203 | `policy.unavailable` | Error | Always |
| 204 | `policy.gap` | Error | Always |
| 210 | `orchestrator.audit` | Information | With all events |
| 211 | `orchestrator.organization_audit` | Information | With all events |
| 212 | `job.created` | Information | With all events |
| 213 | `job.started` | Information | With all events |
| 214 | `job.completed` | Information | With all events |
| 215 | `job.faulted` | Information | With all events |
| 216 | `job.stopped` | Information | With all events |

The IDs 210 to 216 come from the [Orchestrator forwarder](orchestrator-events.md) and describe other jobs. They always have the
level Information, also for a job that failed.

Set `SUPER_SIEM_EVENT_LOG_ALL_EVENTS=true` to write all events. Event 1 is the entry that
the script writes when it creates the log. The record format also has `agent.command`, which
[`super guard`](agent-guard.md) writes to its own files and never to this log.

To find jobs that failed, look for the IDs 102 and 103. The IDs 202 to 204 report a problem with the
[signed policy](signed-policy.md) of a run that can end without an error. ID 102 is a run with
an unhandled exception. ID 103 is a run that its host aborted or that **Terminate Workflow** ended.
Which ID a Robot writes for a failed or a stopped job [has not been checked](robot-compatibility.md#verify-the-event-log-on-a-licensed-test-robot).

- ID 101 does not prove success. A canceled run and a workflow that handles its errors also end with it.
- A job that was killed can lack an end event.
- The events of actions keep their level when the action failed. Read the outcome in the record.

Each event has two texts in this order:

1. **Message**, a summary for people. Event Viewer shows this text.
2. **Record**, the same [JSON record](telemetry/security/1.2.0.md) as in the file.

```text
run.started: Started
Process: ExampleInvoiceExport
Version: 1.2.0
Job: 4a2f8123-aeba-48e1-bea7-9207d521a226
Folder: Training
Robot: demo-robot
User: robot-user
Machine: ROBOT-01
Executor PID: 4120
Executor created: 2026-03-19T10:15:02.3512876Z
```

The IDs, levels, names and the order of the two texts are fixed. A new kind of event gets a new
ID. The summary can change, so programs should read the record.

- Windows shows when an event was written. The time of the action is in the record.
- The folder and Robot name appear only if the workflow
  [passes them to **Super Initialize**](run-context.md#what-is-available).
- The [privacy rules](security-events.md#what-stays-out) of the forwarder apply. Inputs that you
  allowed are only in the record.
- A record above 16,384 characters loses its longest inputs and business properties and then
  other long texts. It says [how many fields are missing](telemetry/security/1.2.0.md#shortened-copies).
  The file has the complete record.
- Event Viewer replaces codes such as `%1` in every text. The record therefore contains `\u0025`,
  which JSON readers turn back into a percent sign. In the summary, a space follows the sign.

### ETW

The forwarder also writes each of these events to Event Tracing for Windows (ETW). That needs no
registration. The provider is `M.Super.Siem` with the ID `e9dfd9e1-0201-51a7-3227-12c37afbd6eb`.
The event IDs and levels are the same. The fields are named `Message` and `Record`.

ETW is for products that listen all the time. Windows drops the events if nobody listens and
reports no error. They therefore never count for **Accepted** or **Delivered**. You can check
them as an administrator. Start a session, run a job and stop the session.

```powershell
logman create trace SuperSecurity -p "{e9dfd9e1-0201-51a7-3227-12c37afbd6eb}" 0xffffffffffffffff 0xff -bs 64 -o super.etl -ets
logman stop SuperSecurity -ets
```

A session [loses events that are larger than its buffer](https://learn.microsoft.com/en-us/windows/win32/api/evntrace/ns-evntrace-event_trace_properties).
A buffer of 64 KB holds every event of the forwarder.

Code inside the executor can also listen with a .NET `EventListener`. As with every .NET event source,
the job waits while such a listener handles an event. The forwarder writes to the other destinations first.

## If the log is not registered

The job continues in every case.

| Machine | Event log | ETW | File, if set | **Delivered** | Robot log |
| --- | --- | --- | --- | --- | --- |
| Registered | Yes | Yes | Yes | True | Nothing |
| Not registered | No | Yes | Yes | False | One `SUPER-D014` line that names the script |
| Windows refuses the event | No | Yes | Yes | False | `SUPER-D009` |
| Registered, but the log keeps its old events | Until it is full | Yes | Yes | False | One `SUPER-D014` line that names the script |
| Linux or macOS | No | No | Yes | False | One `SUPER-D014` line that points to [standard output](#write-to-standard-output-on-linux) |

A test with the result False also logs `SUPER-D009`. If no folder is set, only ETW remains on a
machine without the log. The forwarder never chooses a folder itself.

Windows refuses an event if somebody took away the right to write to the log.

A full log reports no error. An administrator can set it to **Do not overwrite events**, which the
script never does. Windows Server 2025 then accepted every further event, reported success and
dropped it. The forwarder reads this setting at the start of a run and warns, because a job cannot
see whether the log is full. Run the script again to change it, or let another destination keep the events.

## Find the programs that a job started

Windows uses process IDs again after a process has ended. Only the process ID and the creation
time together identify the executor. The record has both, and the time in two forms with a
precision of 100 nanoseconds:

- `io.github.marius_bughiu.super.executor.pid`
- `io.github.marius_bughiu.super.executor.creation_time`, for example `2026-03-19T10:15:02.3512876Z`
- `io.github.marius_bughiu.super.executor.creation_filetime`, the same time as a Windows `FILETIME`

The [sample query](../samples/event-log/README.md#find-the-programs-that-a-job-started) compares
them with `InitiatingProcessId` and `InitiatingProcessCreationTime` in
[`DeviceProcessEvents`](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-deviceprocessevents-table).
It also uses the start and end of the run, because one process can run several workflows. If one of
these events is missing, the result can contain programs of other jobs and says so.

## Collect the events

The [samples](../samples/event-log/README.md) contain a data collection rule for Azure Monitor Agent,
a stanza for the Splunk universal forwarder and a subscription for Windows Event Forwarding.

| Collector | Reading the log |
| --- | --- |
| Azure Monitor Agent | Microsoft does not document the account of the agent. Check the first machine. |
| Splunk universal forwarder | Since version 9.1 it uses a [limited account](https://help.splunk.com/en/data-management/forward-data/universal-forwarder-manual/10.0/install-the-universal-forwarder/install-a-windows-universal-forwarder). Add it to **Event Log Readers**. |
| Windows Event Forwarding | The forwarder runs as **NETWORK SERVICE**. Add it to **Event Log Readers**. |

Defender for Endpoint does not read the log itself. Its
[custom data collection](https://learn.microsoft.com/en-us/defender-endpoint/custom-data-collection)
covers processes, files, images, scripts and network connections. Send the log to a workspace
that is [connected to the Defender portal](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-microsoft-defender).

## Write to standard output on Linux

Set `SUPER_SIEM_STANDARD_OUTPUT_ENABLED=true` in the environment of the Robot to write each
record as one line of JSON to the standard output of the executor. The default is the start and
end of each run and test events. Set `SUPER_SIEM_STANDARD_OUTPUT_ALL_EVENTS=true` for all events.

A line has at most 4,096 bytes and is written at once. Linux then
[does not mix it](https://man7.org/linux/man-pages/man7/pipe.7.html) with the lines of other
processes on the same pipe. A longer record is shortened as described above. **Delivered**
means that the system accepted the line, not that a log driver has stored it.

The UiPath documentation does not say whether the standard output of an executor reaches the log of
the container. This has not been checked with the UiPath Docker image. Run **Test
Security Sink** and look for the line in `docker logs` before you rely on it, and set a folder for the files as well.
On Windows this destination does nothing and logs `SUPER-D014`.

## Why a classic event log

Windows has two kinds of logs. The channel of an instrumentation manifest has named fields.
Its provider needs a [resource file](https://learn.microsoft.com/en-us/windows/win32/wes/writing-an-instrumentation-manifest)
from the message compiler, at a fixed and protected place on every machine. The package would have to
carry a native DLL and the build would need the Windows SDK. A classic log needs only registry
entries. Its text comes from a file of .NET Framework, which is
[part of Windows](https://learn.microsoft.com/en-us/dotnet/framework/install/on-server-2025).

The collectors accept both. Azure Monitor Agent reads
[custom logs created by applications](https://learn.microsoft.com/en-us/azure/azure-monitor/vm/data-collection-windows-events)
and excludes only analytic and debug channels. Splunk and Windows Event Forwarding select a
log by its name. The price is that the two texts have no field names, so their order is part of
the contract. The JSON record in the second text names every value.

## Limits

- Only administrators can clear or remove the log. Every user who can add events can still invent
  them. With `Overwrite`, such a user can also add events until the older ones are replaced.
  Send the events to another system quickly and compare them with the jobs in Orchestrator.
- With `Archive`, no event is replaced. A full log becomes a file that the collectors in the samples do
  not read. The number of these files has no limit, so somebody who adds many events can fill the disk.
- With `Overwrite`, choose a size for the longest outage of the collector, above all if you
  write all events.
- The executor is not always the parent of a program. A program that Windows, a service or an open
  application starts on behalf of a workflow has another parent.
- `host.name` is the short computer name with up to 15 characters. Defender uses the full DNS name.
- Two copies of the package in one process can silence ETW. The event log and the files are
  not affected.
- The events do not name a queue item, because the forwarder does not record transactions yet.

The tests register the log on Windows Server with the script and read the events back. The
event log, ETW and standard output have [not been checked on a Robot](robot-compatibility.md#verify-the-event-log-on-a-licensed-test-robot)
and no collector has read the log yet.
