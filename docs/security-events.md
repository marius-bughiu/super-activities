# Record security events from UiPath jobs

`M.Super.Siem.Activities` records what a job did: which credentials it read,
which services it called and which files and programs it touched. Each action
becomes one JSON line in a private local file. A log collector can send these
lines to your SIEM. A **Send Security Event** activity adds business events.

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
destination `SecurityFile` with its counters.

## What is recorded

Every record has a time, an event name and an outcome. It names the job, the process with its
version, the machine and the user. An action also names its activity and duration.
The [envelope reference](telemetry/security/1.0.0.md) lists every field.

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
| `run.started`, `run.completed`, `run.faulted` | The workflow itself |

Studio shows other labels. For example, `NetHttpRequest` is **HTTP Request**,
`NApplicationCard` is **Use Application/Browser** and `NUITask` is **ScreenPlay**.
The map matches the full type name, so a renamed step keeps its event.
[packages.json](../tools/siem/packages.json) lists each full name and the package
versions in which it was found. **Assign**, **Sequence** and all other activities
produce no records.

### What stays out

- Passwords, secrets, asset values and activity outputs are never recorded.
- Exception messages are never recorded. A failure has the exception type only.
- Input values, including asset names and URLs, need your consent as described below.
- A workflow cannot turn the forwarder on or choose its folder.

Display names, process names and user names are part of a record. Keep secrets
and personal data out of them.

## Record selected inputs

Set `SUPER_SIEM_CAPTURE_INPUTS=true` to record inputs. A step that reads a
credential, asset or secret then adds its asset name and folder. It never adds
anything else. Every other step needs an [activity rule](activity-rules.md) that
lists the input. This project setting allows two more inputs:

```json
[
  {"type":"UiPath.Core.Activities.StartProcess","arguments":["FileName"]},
  {"type":"UiPath.Web.Activities.Http.NetHttpRequest","arguments":["RequestUrl"]},
  {"displayName":"*","arguments":["AssetName","FolderPath"]}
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

## Change what counts as an event

The first match in this order decides:

1. A `securityEvent` in the matching [activity rule](activity-rules.md)
2. The **Activity map** under **Project Settings → Super Security Events**
3. The default map

The activity map adds, changes or removes whole types:

```json
{"Company.Activities.UploadFile":"http.request","UiPath.Core.Activities.MoveFile":"off"}
```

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

A project can remove events with these settings. To prevent that, set
`SUPER_SIEM_ACTIVITY_MAP={}`, `SUPER_EXTENSIONS_ACTIVITY_RULES=[]` and
`SUPER_EXTENSIONS_VOLUME_POLICY={}` in the environment of the Robot. The environment
always wins over the project. An empty rule list also removes the project's argument
lists. If another extension captures arguments, put the rules you need into the variable.
A project can still leave out the package or **Super Initialize**, so check that before you publish.

### Filters and sampling

The [volume policy](volume-control.md) normally keeps only the slowest steps of a successful
run. Security events skip this sampling, `minDurationMs` and the limits per job and minute.
The filters `include`, `exclude` and `maxDepth` and the activity level still apply. A failed
action passes the type and depth filters. The level `Off` always hides an action. Run records
and business events have no filter.

## Record business events

Place **Send Security Event** after a decision that matters to your SOC and give it a fixed
**Event Name**, such as `AccessApproved`. To add details, bind **Event Properties** to a
dictionary and list the allowed names under **Project Settings → Super Security Events →
Business properties**. Other names are dropped. Only text, numbers, Booleans, dates, GUIDs
and time spans up to 256 characters are recorded.

**Accepted** is true when a destination has queued the event. It does not confirm delivery.

## Settings

Set the first six keys in the environment or in the machine file. Workflows, assets and
projects cannot set or hide them. A project can also set the last two.
Add `Super.Siem.` to each key. Changes apply to the next job.

| Key | Environment variable | Default | Meaning |
| --- | --- | --- | --- |
| `Enabled` | `SUPER_SIEM_ENABLED` | `false` | Turn the forwarder on. It also needs a destination. |
| `File.Directory` | `SUPER_SIEM_FILE_DIRECTORY` | None | Absolute local folder for the files |
| `File.MaxFiles` | `SUPER_SIEM_FILE_MAX_FILES` | `1000` | Files to keep, 1 to 10,000 |
| `File.RetentionDays` | `SUPER_SIEM_FILE_RETENTION_DAYS` | `7` | Days to keep a file, 1 to 3,650 |
| `RegisteredSinks` | `SUPER_SIEM_REGISTERED_SINKS` | `false` | Also give records to other Super extensions that accept them, such as [App Insights](app-insights-connection.md) |
| `CaptureInputs` | `SUPER_SIEM_CAPTURE_INPUTS` | `false` | [Record selected inputs](#record-selected-inputs) |
| `ActivityMap` | `SUPER_SIEM_ACTIVITY_MAP` | Default map | JSON object of type names and events, up to 256 entries |
| `Properties` | `SUPER_SIEM_PROPERTIES` | None | Comma-separated names for business properties, up to 16 |

An invalid value turns the forwarder off for the run and logs `SUPER-D014` without the value.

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
then written and flushed to disk. The end of the run waits up to two seconds for the last ones.

| Code | Meaning | What to do |
| --- | --- | --- |
| `SUPER-D008` | No destination accepted an event | Check the queue counters in the run summary. |
| `SUPER-D009` | Writing or the delivery test failed | Check that the folder exists or can be created, its permissions and free space. |
| `SUPER-D010` | **Super Initialize** did not request the additional events | Select both events. Without them the run records and exception types are missing. |
| `SUPER-D014` | A setting is invalid, cleanup was incomplete or an event was withheld | Compare the settings with the table above. |

If a process is killed or the machine stops, records from the last moment can be lost and
there is no `run.completed` or `run.faulted`. Treat a run without a final record as unknown.

## Limits

- Only runs that start with **Super Initialize** are covered. Enforce it with the
  [analyzer rules](governance.md) and compare the job keys with Orchestrator to find gaps.
- The contents of Invoke Code, scripts and programs are not visible. Integration Service
  connectors run in UiPath Cloud, so the record shows only the local step.
- `Closed` means that the activity ended without an exception. An HTTP request can still
  have returned an error status. The Office 365 and Google Workspace send activities can
  [save a draft](https://docs.uipath.com/activities/other/latest/productivity/office365-email-send-mail-connections)
  instead of sending.
- `ui.target` records that a step attached to an application. The path or URL is not an
  activity input, so it cannot be recorded.
- A new or renamed activity class is not recognized until a map entry exists.
- C# entry points run outside activity tracking. Analyzer rule
  [SUPER-007](governance.md) lists them. Coded workflows called from XAML have not been tested.
- The Robot user and local administrators can change or delete the files. Collect them
  quickly. Tamper evidence is planned in [#59](https://github.com/marius-bughiu/super-activities/issues/59).

The automated tests run in a workflow host with stand-ins for the Robot and the UiPath
activities. The [live checks](robot-compatibility.md#verify-security-events-on-a-licensed-test-robot)
on a Robot, in Studio and with a collector have not been run.
