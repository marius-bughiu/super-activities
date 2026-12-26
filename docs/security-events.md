# Record security events from UiPath jobs

`M.Super.Siem.Activities` records what a job did: which credentials it read,
which services it called and which files and programs it touched. Each action
becomes one JSON line in a private local file. A log collector can send these
lines to your SIEM. A **Send Security Event** activity adds business events.
The [Windows event log](event-log.md) is a second destination. It helps to find the job
behind an alert of your endpoint protection.

Nothing is recorded until the operator of the machine turns it on. Values such
as asset names and URLs are left out by default. The records describe what the
workflow reported on this machine. They are not proof against a local
administrator, and the [limits](#limits) matter when you design a detection.

## Turn it on in a test deployment

1. Install `M.Super.Siem.Activities` directly in the UiPath process.
2. Put **Super Initialize** first in each entry workflow. Under **Additional
   events**, select **Run lifecycle** and **Activity faults**. If the project
   has an extension allow-list, add `Super.Siem.Activities.SecurityEventForwarder`.
3. Create a folder that only the Robot user and the collector can read, as described
   in the [file inventory](security/local-artifacts.md#security-events). Set these variables
   in the environment of the Robot and restart it. You can use the protected
   [machine file](machine-configuration.md) instead.

   ```text
   SUPER_SIEM_ENABLED=true
   SUPER_SIEM_FILE_DIRECTORY=C:\ProgramData\SuperActivities\Security
   ```

4. Run a workflow with **Test Security Sink** after **Super Initialize**.
   **Delivered** is true when the test event is on disk.
5. Run the [sample process](../samples/security-events/README.md) and compare
   its records with the job in Orchestrator.

The Robot log confirms the setup. The run summary `SUPER-D016` lists the
destination `SecurityFile` with its counters. The [other destinations](#choose-the-destinations) are
named `SecurityEventLog`, `SecurityOutput`, `SecuritySplunk`, `SecuritySentinel` and `SecuritySyslog`.

## What is recorded

Every record has a time, an event name and an outcome. It names the job, the process with its
version, the machine and the user, and has the process ID and creation time of the executor. An
action also names its activity and duration. The [envelope reference](telemetry/security/1.2.0.md)
lists every field.

| Event | Activity classes in the default map |
| --- | --- |
| `credential.read` | `GetRobotCredential`, `GetUsernamePasswordX`, `GetSecureCredential`, `GetCredential` |
| `asset.read` | `GetRobotAsset` |
| `secret.read` | `GetSecret` |
| `http.request` | `NetHttpRequest`, `HttpClient`, `OrchestratorHttpRequest`, `DownloadFileFromUrl` |
| `mail.send` | `SendMail` (SMTP and Office 365), `SendOutlookMail`, `SendExchangeMail`, `SendMailX`, `SendMailConnections`, `SendEmail`, `SendEmailConnections` |
| `file.write` | `WriteTextFile`, `AppendLine` |
| `file.move` | `MoveFile` |
| `file.delete` | `Delete`, `DeleteFileX`, `DeleteFolderX` |
| `process.start` | `StartProcess` |
| `code.invoke` | `InvokeCode`, `InvokeVBScript` |
| `powershell.invoke` | `` InvokePowerShell`1 `` |
| `python.invoke` | `LoadScript`, `RunScript`, `InvokeMethod` |
| `database.execute` | `ExecuteQuery`, `ExecuteNonQuery`, `InsertDataTable`, `BulkInsert`, `BulkUpdate` |
| `ui.target` | `NApplicationCard` |
| `ai.invoke` | `MLSkills`, `NUITask`, `GenerateChatCompletion` and `GenerateTextCompletion` (OpenAI and Azure OpenAI) |
| `ai.budget` | A used up [budget for AI calls](ai-usage.md), with the package `M.Super.Governance.Activities` |
| `ai.usage` | The [AI usage](ai-usage.md) of the run, with the same package |
| `run.started`, `run.completed`, `run.faulted` | The workflow itself |
| `policy.rejected`, `policy.unavailable`, `policy.gap` | A problem with the operator's [signed policy](signed-policy.md#read-the-reports). Always recorded. |

Studio shows other labels. For example, `NetHttpRequest` is **HTTP Request**,
`NApplicationCard` is **Use Application/Browser** and `NUITask` is **ScreenPlay**.
The map matches the full type name, so a renamed step keeps its event.
[packages.json](../tools/siem/packages.json) lists each full name and the package
versions in which it was found. **Assign**, **Sequence** and all other activities
produce no records. A workflow or an activity can also report an AI call itself. The files then have
one `ai.call` with its [provider, model, result and approval](ai-audit-records.md).

### What stays out

- Passwords, secrets, asset values and activity outputs are never recorded.
- Exception messages are never recorded. A failure has the exception type only.
- Input values, including asset names and URLs, need your consent as described below.
- A text that repeats a credential from Super's own settings is left out or reads
  `Configuration details withheld.` With [failure snapshots](failure-snapshot.md) on, the same
  happens to a step name or input that repeats any setting from an asset.
- A workflow cannot turn the forwarder on or choose its folder.

Display names, process names and user names are part of a record. Keep secrets
and personal data out of them.

## Record selected inputs

Set `SUPER_SIEM_CAPTURE_INPUTS=true` to record inputs. `GetRobotCredential`,
`GetRobotAsset` and `GetSecret` then add their asset name and folder. They never add
anything else. The other three activities that read a credential do not name it:

- `GetUsernamePasswordX` adds at most its Orchestrator folder. By default it adds nothing while
  its display name contains `password`, as its label in Studio does. Super
  [skips the inputs of such steps](telemetry-capture.md#where-filtering-takes-place).
- `GetSecureCredential` and `GetCredential` read the Windows Credential Manager and add nothing.

Every other step needs an [activity rule](activity-rules.md) that lists the input.
This project setting allows two more inputs:

```json
[
  {"type":"UiPath.Core.Activities.StartProcess","arguments":["FileName"]},
  {"type":"UiPath.Web.Activities.Http.NetHttpRequest","arguments":["RequestUrl"]},
  {"displayName":"*","arguments":["AssetName","FolderPath","OrchestratorFolderPath"]}
]
```

Keep the last rule. As soon as a project has rules, a step without a matching
rule records no inputs, and that includes asset names.

Before you list an input, check what it can hold. A URL can contain a token.
Command arguments, connection strings, scripts and message bodies often contain
secrets. The [redaction policy](redaction-policy.md) applies, but it cannot
recognize every secret. A value above 256 characters is left out.

Capture is shared by the whole run. Other installed extensions can read the same
filtered inputs, and exceptions passed as inputs are hidden from all of them.

The [access report](access-report.md) uses these inputs to list the systems of each process.

## Change what counts as an event

The first match in this order decides:

1. A `securityEvent` in the matching [activity rule](activity-rules.md)
2. The **Activity map** under **Project Settings → Super Security Events**
3. The default map

The activity map adds, changes or removes whole types:

```json
{"Company.Activities.UploadFile":"http.request","UiPath.Core.Activities.MoveFile":"off"}
```

The `activity.clr_type` of a record is the name to use in the map, in the `type` of a rule
and in the volume policy.

A rule selects single steps. Use one for Integration Service connectors. All
connectors share one activity class, so its name cannot tell an MCP tool from a
mail service:

```json
[{"displayName":"Run a Tool*","securityEvent":"mcp.invoke"}]
```

Use an action from the table above, `mcp.invoke` or `off`. The default map is short on
purpose. Consider these additions: `UiPath.Core.Activities.CopyFile`, `RenameFileX` and
`MoveFolderX`, the reply and forward activities of your mail package, and
`UiPath.UIAutomationNext.Activities.NGoToUrl`. Clicks and typing are possible too,
but each one becomes a record.

### Keep a project from removing events

The map, the rules and other settings belong to the project, so its developer can hide steps
or stop the forwarder. A [signed policy](signed-policy.md) can require the forwarder for all robots and add
redaction rules above the project's. It has no setting for the activity map and the volume policy.

The environment of the Robot always wins over the project. These values take that choice away from every process on the machine:

```text
SUPER_SIEM_ACTIVITY_MAP={}
SUPER_SIEM_PROPERTIES=Region,OrderNumber
SUPER_EXTENSIONS_ACTIVITY_RULES=[]
SUPER_EXTENSIONS_VOLUME_POLICY={}
SUPER_EXTENSIONS_REDACTION_POLICY={}
SUPER_EXTENSIONS_ALLOWED_EXTENSION_TYPES=Super.Siem.Activities.SecurityEventForwarder
```

Adapt them first, because they apply to all Super extensions:

- List the business properties that you accept, or set a single comma to accept none. The names
  above are examples.
- Empty rules and an empty redaction policy also remove the project's own privacy rules. Another
  extension that captures arguments, such as App Insights, can then send inputs that the project
  had withheld. The built-in redaction stays. Put the rules that you need into the variables.
- Add every other extension that your processes use to the allow-list. If a project's own list
  leaves out the forwarder, nothing is recorded and no warning appears. The extension inventory
  in the [startup line](diagnostics.md#reading-the-log) then lacks the forwarder.

Some versions of Orchestrator can [set variables for a process](configuration.md#set-variables-in-orchestrator).
They win over the machine file. Treat the right to edit them like the right to change every
setting in this guide.

Some gaps remain. A project can leave out the package or **Super Initialize**. Apart from the map,
the property list and the settings for Splunk, Sentinel and syslog, a Super setting that refers to a missing
asset stops all Super extensions for the run and logs `SUPER-D004`. Set
`SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE=true` to [fail such a job](configuration.md).
Compare the jobs in Orchestrator with the records to find the others.

A project's sensitive names still hide inputs and business properties with these names. The
extensions that `RegisteredSinks` includes also apply the project's rules for whole events and
can leave some out. The files keep them.

### Filters and sampling

The [volume policy](volume-control.md) normally keeps only the slowest steps of a successful
run. Security events skip this sampling, `minDurationMs` and the limits per job and minute.
The filters `include`, `exclude` and `maxDepth` and the activity level still apply. A failed
action passes the type and depth filters. The level `Off` always hides an action. Run records
and business events have no filter.

## Record business events

Place **Send Security Event** after a decision that matters to your SOC and give it a fixed
**Event Name**, such as `AccessApproved`. To add details, add rows to **Event Properties**.
Each row has a fixed name and a value expression. List the allowed names under **Project
Settings → Super Security Events → Business properties**. Other names are dropped. Only text,
numbers, Booleans, dates, GUIDs and time spans up to 256 characters are recorded.

**Accepted** is true when a destination has queued the event. It does not confirm delivery.
It is false if every destination takes only runs and tests.

If the operator turned on the [audit trail](audit-trail.md), it records the event too, whether or not the forwarder
is on. It counts as a destination for **Accepted**, and the same list of business properties applies.

## Forward events from Orchestrator

The events above come from inside a job. **Forward Orchestrator Events** adds what Orchestrator knows: the audit of the
tenant or organization and the start and end of jobs. It uses the same destinations and moves on only after each of them
has confirmed the events. See [Forward audit and job events from Orchestrator](orchestrator-events.md) for the permissions,
the checkpoint and the personal data in these events.

## Choose the destinations

Turn on one or more of these. They all get the same records and work independently, so a full disk, a
missing event log or an outage of a server does not stop the others.

| Destination | Turn it on with | Events |
| --- | --- | --- |
| [Files](#read-the-files) | `SUPER_SIEM_FILE_DIRECTORY` | All |
| [Windows event log and ETW](event-log.md) | `SUPER_SIEM_EVENT_LOG_ENABLED=true` and a script for the administrator | Runs and tests, or all |
| [Standard output on Linux](event-log.md#write-to-standard-output-on-linux) | `SUPER_SIEM_STANDARD_OUTPUT_ENABLED=true` | Runs and tests, or all |
| [Splunk HTTP Event Collector](splunk.md) | `SUPER_SIEM_SPLUNK_URL` and `SUPER_SIEM_SPLUNK_TOKEN` | All |
| [Microsoft Sentinel](sentinel.md) | `SUPER_SIEM_SENTINEL_ENDPOINT` and `SUPER_SIEM_SENTINEL_RULE_ID` | All |
| [Syslog receiver](syslog.md), also with CEF or LEEF | `SUPER_SIEM_SYSLOG_ADDRESS` | All |
| Other Super extensions, such as [App Insights](app-insights-connection.md) | `SUPER_SIEM_REGISTERED_SINKS=true` | All |

## Find suspicious actions

The [detection rules](../detections/README.md) in Sigma, KQL and SPL find, for example, a credential that a process has never
read before, many deletions in Orchestrator, and jobs and robots that send no security events.

## Settings

Set all keys except the last two in the environment or in the machine file. Workflows, assets and
projects cannot set or hide them. An asset can hold only the value of `Splunk.Token`,
`Sentinel.ClientSecret` and `Sentinel.CertificatePassword`. A project can also set the last two.
Add `Super.Siem.` to each key. Changes apply to the next job.

| Key | Environment variable | Default | Meaning |
| --- | --- | --- | --- |
| `Enabled` | `SUPER_SIEM_ENABLED` | `false` | Turn the forwarder on. It also needs a destination. |
| `File.Directory` | `SUPER_SIEM_FILE_DIRECTORY` | None | Absolute local folder for the files |
| `File.MaxFiles` | `SUPER_SIEM_FILE_MAX_FILES` | `1000` | Files to keep, 1 to 10,000 |
| `File.RetentionDays` | `SUPER_SIEM_FILE_RETENTION_DAYS` | `7` | Days to keep a file, 1 to 3,650 |
| `EventLog.Enabled` | `SUPER_SIEM_EVENT_LOG_ENABLED` | `false` | Write to the [Windows event log](event-log.md) and ETW |
| `EventLog.AllEvents` | `SUPER_SIEM_EVENT_LOG_ALL_EVENTS` | `false` | Write actions, business events and [AI records](ai-audit-records.md) there too, not only runs and tests |
| `StandardOutput.Enabled` | `SUPER_SIEM_STANDARD_OUTPUT_ENABLED` | `false` | Write to [standard output](event-log.md#write-to-standard-output-on-linux) on Linux |
| `StandardOutput.AllEvents` | `SUPER_SIEM_STANDARD_OUTPUT_ALL_EVENTS` | `false` | Write actions, business events and [AI records](ai-audit-records.md) there too, not only runs and tests |
| `Splunk.Url` | `SUPER_SIEM_SPLUNK_URL` | None | Address of the [HTTP Event Collector](splunk.md) |
| `Splunk.Token` | `SUPER_SIEM_SPLUNK_TOKEN` | None | Its token, or `asset:Name`. The machine file accepts only `asset:Name`. |
| `Splunk.Index` | `SUPER_SIEM_SPLUNK_INDEX` | Index of the token | Lowercase name of the index |
| `Splunk.SourceType` | `SUPER_SIEM_SPLUNK_SOURCE_TYPE` | `super:security` | Source type of the events |
| `Splunk.Source` | `SUPER_SIEM_SPLUNK_SOURCE` | `M.Super.Siem.Activities` | Source of the events |
| `Splunk.Host` | `SUPER_SIEM_SPLUNK_HOST` | Machine name | Host of the events |
| `Splunk.Compress` | `SUPER_SIEM_SPLUNK_COMPRESS` | `false` | Compress requests with gzip |
| `Splunk.Acknowledge` | `SUPER_SIEM_SPLUNK_ACKNOWLEDGE` | `false` | [Ask whether the events are indexed](splunk.md#ask-for-acknowledgements) and send missing ones again |
| `Sentinel.Endpoint` | `SUPER_SIEM_SENTINEL_ENDPOINT` | None | Logs ingestion [address](sentinel.md#the-address) for Microsoft Sentinel |
| `Sentinel.RuleId` | `SUPER_SIEM_SENTINEL_RULE_ID` | None | Immutable ID of the data collection rule |
| `Sentinel.Stream` | `SUPER_SIEM_SENTINEL_STREAM` | `Custom-SuperSecurity_CL` | Stream of the rule |
| `Sentinel.TenantId` | `SUPER_SIEM_SENTINEL_TENANT_ID` | None | Tenant of an application. Leave it out for a [managed identity](sentinel.md#the-identity). |
| `Sentinel.ClientId` | `SUPER_SIEM_SENTINEL_CLIENT_ID` | None | ID of the application, or of one of several managed identities |
| `Sentinel.ClientSecret` | `SUPER_SIEM_SENTINEL_CLIENT_SECRET` | None | Secret of the application, or `asset:Name`. The machine file accepts only `asset:Name`. |
| `Sentinel.CertificateThumbprint` | `SUPER_SIEM_SENTINEL_CERTIFICATE_THUMBPRINT` | None | Certificate of the application in the Windows store |
| `Sentinel.MachineStore` | `SUPER_SIEM_SENTINEL_MACHINE_STORE` | `false` | Look for it in the store of the machine |
| `Sentinel.CertificatePath` | `SUPER_SIEM_SENTINEL_CERTIFICATE_PATH` | None | The same as a PFX file |
| `Sentinel.CertificatePassword` | `SUPER_SIEM_SENTINEL_CERTIFICATE_PASSWORD` | None | Password of that file, with the rules of the secret |
| `Sentinel.TokenFile` | `SUPER_SIEM_SENTINEL_TOKEN_FILE` | None | File with the token of a federated identity provider |
| `Syslog.Address` | `SUPER_SIEM_SYSLOG_ADDRESS` | None | Address of the [syslog receiver](syslog.md), such as `tls://siem.example.com:6514` |
| `Syslog.Format` | `SUPER_SIEM_SYSLOG_FORMAT` | `json` | `json`, `cef` or `leef` |
| `Syslog.Framing` | `SUPER_SIEM_SYSLOG_FRAMING` | `octet-counting` | `octet-counting` or `newline` |
| `Syslog.Facility` | `SUPER_SIEM_SYSLOG_FACILITY` | `16` | Number of the syslog facility, 0 to 23 |
| `Syslog.MaxBytes` | `SUPER_SIEM_SYSLOG_MAX_BYTES` | `8192` | Longest message in bytes, 4,096 to 65,536 |
| `FlushTimeoutSeconds` | `SUPER_SIEM_FLUSH_TIMEOUT_SECONDS` | `5` | Time for all destinations together at the end of a run, 1 to 60 |
| `RegisteredSinks` | `SUPER_SIEM_REGISTERED_SINKS` | `false` | Also give records to other Super extensions that accept them |
| `CaptureInputs` | `SUPER_SIEM_CAPTURE_INPUTS` | `false` | [Record selected inputs](#record-selected-inputs) |
| `ActivityMap` | `SUPER_SIEM_ACTIVITY_MAP` | Default map | JSON object of type names and events, up to 256 entries |
| `Properties` | `SUPER_SIEM_PROPERTIES` | None | Comma-separated names for business properties, up to 16 |

An invalid value for a `Splunk.`, `Sentinel.` or `Syslog.` key turns off this destination alone for the run. So does a mistake or a missing asset
in the [outbound HTTP settings](outbound-http.md), unless another extension needs these settings too. Any other
key except the last two turns the whole forwarder off. A map or
property list that is invalid or refers to a missing asset falls back to its default, and recording
continues. All cases log `SUPER-D014` without the value.

## Read the files

Each run writes to a file of its own, named `super-security-<UTC time>-<random ID>.jsonl`.
A new file starts after 4 MiB or one day, and when a suspended job resumes. Each line is a
complete JSON object. Cleanup runs when a file is created. It deletes files older than the
retention period and then the oldest ones above the limit. A file that a job still has open
is kept. The [file inventory](security/local-artifacts.md#security-events) covers permissions and disk use.

For the collector:

- Follow the files by name pattern and read whole lines.
- Use `io.github.marius_bughiu.super.security.time` as the event time and the
  `security.id` field to remove duplicates.
- On Windows, open files with read and write sharing. Move or delete a file only when the
  job has closed it. If a file disappears during a run, the job starts another one.
- Keep the retention period longer than the longest outage of the collector.

A Splunk source type can look like this. The names follow the
[props.conf reference](https://help.splunk.com/en/data-management/splunk-enterprise-admin-manual/10.2/configuration-file-reference/10.2.8-configuration-file-reference/props.conf).
This example has not been tested with an indexer.

```ini
[super:security]
SHOULD_LINEMERGE = false
TIME_PREFIX = security\.time":"
TRUNCATE = 70000
KV_MODE = json
```

## Delivery and failures

Recording never changes the outcome of a job. Records wait in memory for up to 100 ms and are
then written and flushed to disk. Splunk, Microsoft Sentinel and syslog get them [after a second](splunk.md#delivery). The end of the run
waits up to five seconds for the last ones, for all destinations together. `FlushTimeoutSeconds` changes this limit.
Super then cancels what is left and gives the destinations up to one more second to log what they lost. Other Super
extensions have limits of their own.
**Delivered** of **Test Security Sink** is true only if every destination accepted the test event. Other events that got
lost or still wait for a confirmation do not change it.

| Code | Meaning | What to do |
| --- | --- | --- |
| `SUPER-D008` | No destination accepted an event | Check the queue counters in the run summary. |
| `SUPER-D009` | Writing or the delivery test failed | Check that the folder exists or can be created, its permissions and free space. Check whether the [event log](event-log.md#if-the-log-is-not-registered) is registered and accepts events. See also the messages of [Splunk](splunk.md#if-nothing-arrives), [Microsoft Sentinel](sentinel.md#if-nothing-arrives) and [syslog](syslog.md#if-nothing-arrives). |
| `SUPER-D010` | **Super Initialize** did not request the additional events | Select both events. Without them the run records and exception types are missing. |
| `SUPER-D040`, `SUPER-D041`, `SUPER-D042` | Forwarding from Orchestrator is incomplete or repeats events | See [If events are missing](orchestrator-events.md#if-events-are-missing). |
| `SUPER-D014` | A setting or an event name is invalid, a destination is not available on this machine, an event was withheld or cleanup was incomplete | The message says which one. Compare the settings with the table above. |

If the host aborts a run, the actions that were still running are recorded with the outcome
`Aborted` before the final record. Their result is unknown. If a process is killed or the
machine stops, records from the last moment can be lost and there is no `run.completed` or
`run.faulted`. Treat a run without a final record as unknown.

## Limits

- Only runs that start with **Super Initialize** are covered. Enforce it with the
  [analyzer rules](governance.md) and compare the job keys with [Orchestrator](orchestrator-events.md#events) to find gaps.
- The contents of Invoke Code, scripts and programs are not visible. Integration Service
  connectors run in UiPath Cloud, so the record shows only the local step.
- `Closed` on an action does not prove success. A step with **Continue on error** hides its
  failure and also ends as `Closed`. UiPath's
  [HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request) has
  this option on by default. Set it to `False` wherever a failure matters to you. An HTTP
  request can also have returned an error status.
- `mail.send` means sent or saved as a draft. Of the mapped activities, only the SMTP one has
  no draft option. Office 365 **Send Email** saves a draft
  [by default](https://docs.uipath.com/activities/other/latest/productivity/office365-email-send-mail-connections).
- A step that never ran leaves no record, for example a canceled branch of **Parallel**. If
  the forwarder could not see whether a step ran, it records `Canceled` or `Faulted` without a
  duration. This can happen after a suspended job resumes or if **Super Initialize** runs late.
  An abort after a resume leaves out the steps that had started before the suspension.
- `ui.target` records that a step attached to an application. The path or URL is not an
  activity input, so it cannot be recorded.
- A new or renamed activity class is not recognized until a map entry exists.
- C# entry points run outside activity tracking. Analyzer rule
  [SUPER-007](governance.md) lists them. A step of the [coded workflow adapter](coded-workflows.md) becomes a security event only if a rule sets `securityEvent`. Coded workflows called from XAML have not been tested.
- The Robot user and local administrators can change or delete the files. Only administrators can
  clear the [Windows event log](event-log.md#limits), but other users can add false events to it. By
  default they can add so many that older events are replaced. Collect the records quickly. The
  [audit trail](audit-trail.md) keeps a signed copy in which a change shows.

The automated tests run in a workflow host with stand-ins for the Robot and the UiPath
activities. The [live checks](robot-compatibility.md#verify-security-events-on-a-licensed-test-robot)
on a Robot, in Studio and with a collector have not been run.
