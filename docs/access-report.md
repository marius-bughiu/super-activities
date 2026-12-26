# Report observed access

`super access usage-report` answers two questions about your robots:

- Which assets, hosts, databases, shares, programs and AI endpoints did each process use, and when?
- Which access of a robot account did no event use?

It reads the [security events](security-events.md) that Super recorded and changes nothing. Use the result as evidence
for an access review. **It is no proof that an access is not needed.** The [limits](#what-the-report-cannot-see) say why.

**Verification status.** The report is tested with [synthetic events](../samples/access-report/README.md) and the grants
with a simulated Orchestrator. Exports of a real Azure or Splunk tenant and a live Orchestrator are
[not verified](robot-compatibility.md#verify-the-access-report-on-live-systems).

## Before you start

1. Install the [Security Event Forwarder](security-events.md) in the processes that you want to review.
   Processes without **Super Initialize** leave no events.
2. Set `SUPER_SIEM_CAPTURE_INPUTS=true`. Without it, a record says that a credential was read, but not which one.
3. List the inputs that name a system in the [activity rules](security-events.md#record-selected-inputs), such as
   `RequestUrl` or `FileName`. The report uses only the host or the share, but the event file holds the
   whole filtered value. Check what an input can contain before you list it. Keep `FolderPath` and
   `OrchestratorFolderPath` in the rules. They show when a step reads from another folder.
4. Set **Folder name** on Super Initialize to the full path, such as `Finance/Invoices`. Otherwise most events do not say
   in which folder the job ran. A name without a slash stands for every folder whose path ends with it. Start the path of a
   root folder with a slash, as in `/Finance`, if another folder ends with the same name.
5. Export a destination that has all events. By default the
   [Windows event log and standard output](security-events.md#choose-the-destinations) have only runs and tests. They need
   `SUPER_SIEM_EVENT_LOG_ALL_EVENTS=true` or `SUPER_SIEM_STANDARD_OUTPUT_ALL_EVENTS=true`.
6. If queues, storage buckets or UI applications matter to you, [record them yourself](#queues-buckets-and-ui-applications).
7. Collect events for the whole period. Ninety days miss a task that runs once a year.

### Queues, buckets and UI applications

The report does not see these without your help. The [default map](security-events.md#what-is-recorded) has no event for
**Add Queue Item**, **Get Transaction Item** or the storage bucket activities. **Use Application/Browser** gives a
`ui.target` event, but its application is not an activity input and cannot be recorded.

Put **Send Security Event** next to such a step, with an **Event Name** such as `QueueUsed` and a row in
**Event Properties**. Allow the names of the rows with `SUPER_SIEM_PROPERTIES=QueueName,StorageBucketName,Application`. An event with
`QueueName` = `Orders` then appears as the queue `Orders` of the process.

## Create a report

```sh
super access usage-report ./events --grants grants.json --mapping mapping.json \
  --as-of 2026-03-31 --output ./access-2026-q1
```

| Option | Meaning |
| --- | --- |
| Files or folders | A folder stands for its `.jsonl`, `.json` and `.csv` files, without subfolders. Name every file once, because the report counts records and does not look for duplicates. |
| `--output` | New folder for the report. An existing folder is an error. |
| `--grants` | [Grants](#collect-the-grants) to compare with. Without them the report lists only what was used. |
| `--mapping` | [Names](#map-columns-and-accounts) of columns and accounts |
| `--days` | Length of the window and the number of days that you consider enough. 1 to 3660, by default 90. |
| `--as-of` | End of the window. A date such as `2026-03-31` includes that whole day. A time needs a zone, as in `2026-03-31T18:00:00Z`. The default is now. |

All times are UTC. The start belongs to the window and the end does not. With `--as-of 2026-03-31` and 90 days it goes
from 2026-01-01 00:00 to 2026-04-01 00:00. The same input with the same `--as-of` gives the same bytes.

The command prints how many days of the window had no event for each process. It warns if the first and the last
event are closer together than `--days`.

| Exit code | Meaning |
| --- | --- |
| 0 | No finding. Without grants, the report was written. |
| 1 | An access is `unused` or its account was not observed. |
| 2 | Invalid input, a failure or a cancellation. There is no report. |
| 3 | The report is incomplete: a line or row was not readable, a query result can be partial or only a preview, or a list of grants is missing. |

Here 3 wins over 1, because a missing event can turn a finding into a false one.

## Inputs

The command recognizes the format from the content of a file.

| Source | How to export it |
| --- | --- |
| Files of the forwarder | Use the `super-security-*.jsonl` files as they are. |
| Log Analytics and Microsoft Sentinel | CSV from the portal, the JSON of the [query API](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/api/response-format) or the output of `az monitor log-analytics query --output json` |
| [Splunk](splunk.md) | CSV, or JSON from the [search export](https://help.splunk.com/en/splunk-enterprise/search/search-manual/10.4/export-search-results/export-data-using-the-splunk-rest-api) or the results endpoint, with the output mode `json` |

Every 1.x version of the [record format](telemetry/security/1.2.0.md) works, and unknown fields are ignored. Lines
that hold no such record are counted. Their text is never shown. JSON Lines and CSV files can be larger than
the memory. One JSON document can have up to 128 MiB and one line or CSV record up to 1 MiB.

The results of a preview are skipped, because they are not final. If a file has only a preview, or if a preview reports a problem,
the report is incomplete. Leave out a file with only a preview if you also pass the final result.

A field of a row can have only one value. Splunk returns a list if it found a field twice. If the values of the list differ, or
if two columns stand for the same field and differ, the row is unreadable. The same applies to a cell of a CSV file with
different lines. A `_raw` or `RawData` column with the original record avoids this too.

Leave out the files of the [audit trail](audit-trail.md). They repeat the actions under other IDs, and their signature
lines count as unreadable.

**Export the original record if you can.** The command reads it from a `RawData` or `_raw` column. This avoids
every question about column names and time formats:

```kusto
RobotEvents_CL
| where TimeGenerated between (datetime(2026-01-01) .. datetime(2026-04-01))
| distinct RawData
```

```text
index=rpa_security sourcetype="super:security" | dedup event_id | table _raw
```

The names of the table and the index are examples. The table of the [Sentinel destination](sentinel.md#columns) has no `RawData`
column, and its inputs are together in one column that the command does not read. A report from it could not name assets or addresses.
Turn on the [local files](security-events.md#read-the-files) too and use them for the report.

**Check that Azure returned everything.** A query returns at most
[500,000 rows and about 100 MiB](https://learn.microsoft.com/en-us/azure/azure-monitor/service-limits), whichever comes
first. With records of about 1 KB, 100 MiB is reached near 100,000 records. Split a long period into several queries and pass all files.
Count the records of each query and compare the sum with `events`, `outsideWindow`, `ignored` and `unreadable` under
`input` in `report.json`:

```kusto
RobotEvents_CL
| where TimeGenerated between (datetime(2026-01-01) .. datetime(2026-04-01))
| distinct RawData
| count
```

Only the JSON of the query API and the JSON of Splunk can hold an error next to the results. The report is then incomplete. It is also
incomplete if a CSV file or a JSON document has exactly 500,000 rows. A CSV file or the output of `az` that was cut at the size
limit gives no sign, so a missing event can make an access look unused.

Separate columns work too, under the name of the field with or without `io.github.marius_bughiu.super.`, for example
`security.event`. From Splunk the [short names](splunk.md#field-names) `event_name`, `app`, `user` and `_time` are also known.
A time must have a zone, such as `2026-03-19T10:15:30Z`. We could not confirm the time format of a CSV export from the
Azure portal, so write the column as text yourself:

```kusto
| extend EventTime = strcat(format_datetime(TimeGenerated, 'yyyy-MM-dd'), 'T', format_datetime(TimeGenerated, 'HH:mm:ss.fffffff'), 'Z')
```

### Map columns and accounts

If you send the files to a table of your own, its columns have the names that you chose. Name them in a mapping file.
The value is a field of the record, or `record` for a column that holds the whole record.

```json
{
  "columns": {
    "EventTime": "security.time",
    "EventName_s": "security.event",
    "Process_s": "service.name",
    "User_s": "user.name",
    "Asset_s": "activity.argument.AssetName"
  },
  "accounts": {
    "svc-invoice": "invoice-robot"
  }
}
```

The fields are `security.time`, `security.event`, `security.version`, `service.name`, `user.name`, `robot.name`,
`folder.name`, `activity.clr_type`, `ai.server`, `gen_ai.provider.name`, `gen_ai.request.model`, `record` and any
`activity.argument.` or `property.` name. Always export `activity.clr_type`. A rule can give a step that reads a credential
another event, and then only this field shows it.

An event has the user of the operating system and, if you set it, **Robot name** of Super Initialize. Neither has to match the
account in Orchestrator. Add each difference to `accounts`. The case of a name does not matter. The robot
name comes first. If only the user is in the grants, the user counts. A name that the [redaction policy](redaction-policy.md)
replaced stands for nobody, unless `accounts` has an entry for its token.

## Collect the grants

```sh
super access grants --deployment cloud --organization acme --tenant operations \
  --auth external --scope 'OR.Folders.Read OR.Users.Read OR.Assets.Read' --output grants.json
```

The [deployment and the credentials](cli.md#list-orchestrator-jobs) work as in `super jobs`. The command sends
only GET requests and never asks for the value of an asset. The grants are a separate file, so that you
can review it, keep it with the report and repeat the report without a connection. You can also write it by hand or
from another export. Its [schema](access/grants-1.0.0.schema.json) describes the fields and the
[sample](../samples/access-report/grants.json) is an example.

| Read | Endpoint | [Permission](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/permissions-per-endpoint) |
| --- | --- | --- |
| Folders that the identity can see | `GET /odata/Folders` | Folders.View or Subfolders.View |
| Accounts of a folder with own and inherited roles | [`GET /odata/Folders/…GetUsersForFolder`](https://docs.uipath.com/orchestrator/standalone/2026.10/api-guide/folders-requests) | The same, and Users.View |
| Names and types of the assets, and the accounts with a value of their own | `GET /odata/Assets` | Assets.View in the folder |

UiPath documents the folder request for Automation Cloud, Automation Suite and standalone. Its public guide does not
list the OAuth scopes of an endpoint. The scopes above come from the Swagger definition as published clients repeat it, so
check them on the Swagger page of your Orchestrator (`/swagger`). The endpoints are not verified on a
live system of any of the three.

The report needs the type of each account to tell robots from people and groups. The
[example of UiPath](https://docs.uipath.com/orchestrator/standalone/2026.10/api-guide/folders-requests) for the folder
request does not show a `Type`. If your Orchestrator sends none, the file has the type `Unknown` and `accountTypes` under `unread`, and
the exit code is 3. An `Unknown` account is not reported as a robot. Replace the type of each robot account with
`DirectoryRobot` and remove `accountTypes` from the lists.

A folder that refuses a list is named under `unread`. The command then exits with 3, and a report from this file is
incomplete. It never calls a missing entry unused. In a file that you write yourself, an account without a type is a robot.
Several entries for one account in a folder count as one with all their roles. If the sign-in or the list of folders fails, there is no file.
The [client](orchestrator.md) handles paging and rate limits. A tenant with many folders needs two or three requests for each.

**Not in the grants**, because the API has no documented way or the report does not read it:

- **A folder that the identity cannot see.** The API leaves it out without a message. Use an identity that can view
  all folders.
- **Who can read a single asset.** Orchestrator grants assets through the folder. The report assumes that every
  account of a folder can read its assets, except for assets that have values only for some accounts. A role without
  Assets.View narrows this.
- **Credential stores.** Automation Cloud can [limit a store to folders](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-credential-stores).
  We found no documented API for this setting, or for the access scope of an asset.
- **Members of a group.** The report does not look up who belongs to a group. A robot account that has access only
  through a group can be missing.
- **Queues and buckets.** The integration map shows their use only if you [record it](#queues-buckets-and-ui-applications).
- **Access outside Orchestrator**, such as databases, shares and accounts of applications.

## The files

| File | Content |
| --- | --- |
| `report.json` | Everything below, with the window, the warnings, the days without events and what was not readable |
| `integration-map.csv` | Each process and account with its targets, the number of events and the first and last one |
| `observed-inventory.json` | The targets of each process, for comparison with a declaration |
| `unused-access.csv` | Findings only. Written with `--grants`. |
| `entitlements.csv` | All access of the robot accounts with its status. Written with `--grants`. |

A target has one of these kinds:

| Kind | Name | Comes from |
| --- | --- | --- |
| `asset`, `credential`, `secret` | Asset name | `AssetName` of a read |
| `queue`, `bucket` | Name | `QueueName` or `QueueType`, `BucketName` or `StorageBucketName` of an [event that you add](#queues-buckets-and-ui-applications) |
| `folder` | Path or name | Folder of the step and of the job |
| `host` | Host, with a port that is not the default | Any recorded URL, or the server of a mail |
| `database` | Server and database | `ConnectionString`, `Server` or a URL of a database step |
| `share` | `\\server\share` | Any recorded UNC path or `file://` URL |
| `application` | Name without a folder | `FileName` of a started program, or an input or property called `Application`. A text with arguments is no name. |
| `ai` | Host or label | `ai.server`, or the provider of an [AI call](ai-audit-records.md) |
| `model` | Provider and model | `gen_ai.request.model` |

The `folder` of an asset is the one that the step recorded, or else the folder of the job.
If neither the event nor the class of the step says what kind of asset it read, the kind is `asset`.
An attempt counts, whether it succeeded or not. An event without a recognizable target is counted per process. So is one that
names a target and hides another one, such as a URL without a readable host or a `QueueName` that reads `[redacted]`. This also applies to
business events. An AI call with only a model does not say where the model runs, so it counts too. So does a step
whose only target comes from an input that does not say where the step went, such as a URL in the text for a file.

The class of a step decides whether it reads an asset, a credential or a secret, even if an
[activity rule](security-events.md#change-what-counts-as-an-event) gives it another event.

Local files are not listed. A file is local if its path starts with a drive or is relative, or if it starts with one slash.
The report reads it from `FileName`, `FilePath`, `Path`, `Destination`, `From`, `To` or `Target`. If such an input is
missing, hidden or not a clear path, the operation counts as one without a target. A move or a copy needs both paths.

### Status of an access

| Status | Meaning |
| --- | --- |
| `used` | An event has this account and this asset, and the folder of the step. If the step recorded no folder, the folder of the job counts. A role is used if the account worked in its folder. |
| `possibly-used` | An event can mean this access, but leaves the account, the folder or the asset open. |
| `unused` | The account has events of actions, and none of them can mean this access. A finding. |
| `account-not-observed` | No event shows what this account did. It has no event at all, or only records of runs and business events. Check the mapping, whether its processes use Super and whether the export has all events. A finding. |

An event leaves something open more often than you may expect:

- A read without a recorded folder can belong to any folder. An asset with the same name in another folder is therefore
  `possibly-used`, and so is the role that the account needs there. If the read has no name either, this applies to every asset of its kind.
- **Get Username/Password** never records the name of its credential, and by default not its folder.
- An event with a name but no kind of asset can mean an asset, a credential or a secret. A business event with `AssetName` is an
  example. An asset without a known type in the grants can also be of each kind.
- An event with the folder of a step still shows the folder of the job. If that one is missing or a short name, the roles
  in each folder that it can mean are `possibly-used`.
- A `FolderPath` that starts with `/` or `.` depends on the [folder of the job](https://docs.uipath.com/activities/other/latest/workflow/get-robot-asset).
  The report does not resolve it.
- Super can [replace a name](redaction-policy.md) in the event, for example with `[redacted]` if it looks like an email address.
  Such a name counts as no name.
- A name that a robot account shares with a person or a group can mean either of them.

The report lists robot accounts. People, groups and applications appear only if an event has their name.

### Import into identity governance

`entitlements.csv` and `unused-access.csv` have one row for each account and access and are sorted by account. This is
the layout that delimited file imports commonly describe, for example
[SailPoint](https://documentation.sailpoint.com/connectors/delimited_file/saas/help/schema.html). No product was
tested. Map the columns in its import settings.

| Column | Content |
| --- | --- |
| `account`, `accountType` | Name in Orchestrator, and its type such as `DirectoryRobot` |
| `entitlementId` | `type:folder:name`. It stays the same in every report. A name that is withheld or cut ends with `#` and the first 16 hexadecimal digits of its SHA-256 hash |
| `entitlementType` | `folder-role`, `asset`, `credential` or `secret` |
| `entitlement`, `folder` | Role or asset, and the path of its folder |
| `status`, `useCount`, `lastUsed` | [Status](#status-of-an-access), number of events and time of the last one |
| `windowStart`, `windowEnd` | The window of the report |

The files are UTF-8 without a byte order mark, with every value in quotes. A name that starts with
`=`, `+`, `-`, `@`, a tab or a line break gets an apostrophe in front, because a [spreadsheet could run it](https://owasp.org/www-community/attacks/CSV_Injection).
Use the JSON file if you need such a name unchanged.

### Observed inventory

[observed-inventory-1.0.0.schema.json](access/observed-inventory-1.0.0.schema.json) describes `observed-inventory.json`, and the
[sample](../samples/access-report/expected/observed-inventory.json) is an example. Processes are sorted by name and
targets by kind, folder and name. The file does not name accounts. Later 1.x versions can add fields and
kinds, so ignore those that you do not know.

`withoutTarget` counts events that did not say everything that they reached, or whose folder is hidden. Each event counts once.
A target with a `[withheld]` name is not listed, and its event counts here too. A comparison with a
declaration cannot be complete while this list has entries. An empty list does not prove that the inventory is complete. Steps
that the event map does not cover, such as those for queues, leave no trace in it.

## What stays out

The files hold names and never values. From a URL only the host and the port are kept, from a connection string only
the server and the database, and from a path only the share. User information, queries, commands and other
settings are dropped. A program or an application with arguments has no name in the report, because an argument can be a
password. A name that the [secret detectors](redaction-policy.md) recognize becomes `[withheld]` and is counted. They cannot know every secret, so do not put one into the name of an
asset, a process or a folder. Control characters are replaced, and a name above 1000 characters is shortened. The report compares
the full names. Two names that look the same in a file stay two rows.

The report still shows how your robots work and which accounts exist. Store it like other access review evidence.

## What the report cannot see

- Jobs without Super Initialize, and steps that the [event map](security-events.md) does not cover or that a project turns `off`.
- Requests inside **Invoke Code**, coded workflows, libraries or programs that a job starts.
- Inputs that are not recorded, because a rule is missing or the display name contains a word such as `password`.
- A path on a mapped drive. It looks like a local file.
- A step other than a read of an asset that works in another folder without recording it. Only the role in the folder of the job
  then counts as used.
- An asset that was removed or renamed before you collected the grants.
- Work outside the window, such as a task at the end of the year.
- Records that were lost before the export. See [delivery](sink-delivery.md).

Confirm a finding with the owner of the process before you remove an access.

## Limits

The memory depends on the number of different targets and not on the number of events. More than 100,000 different
combinations of process, account, folder and target end the command without a report, because a shortened report could
call a used access unused. Report on fewer processes at once. The grants can have 256 MiB and give up to
1,000,000 entries.
