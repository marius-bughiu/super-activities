# Collect the security events of UiPath jobs from Windows

These files collect the event log `SuperActivities` of a robot machine and find
the programs that a job started. First [register the log and turn it on](../../docs/event-log.md).

| File | Use |
| --- | --- |
| [data-collection-rule.json](data-collection-rule.json) | Azure Monitor Agent, for a Log Analytics or Microsoft Sentinel workspace |
| [inputs.conf](inputs.conf) | Splunk universal forwarder |
| [subscription.xml](subscription.xml) | Windows Event Forwarding |
| [job-processes.kql](job-processes.kql) | Query in Microsoft Defender or Microsoft Sentinel |

The tests of this repository parse each file and compare its names with the code. On
Windows they also run the XPath filters against a registered log and find
the JSON record in the XML of an event with the pattern of the query. No file has been used
with a real agent, forwarder, collector or tenant yet. [#254](https://github.com/marius-bughiu/super-activities/issues/254)
tracks these checks.

## Azure Monitor Agent

1. Replace the location and the workspace ID in
   [data-collection-rule.json](data-collection-rule.json) and create the
   [data collection rule](https://learn.microsoft.com/en-us/azure/azure-monitor/data-collection/data-collection-rule-samples).
   In the portal, choose **Windows Event Logs**, **Custom** and paste only the XPath.
2. Associate the rule with the robot machines.
3. Run a job and look for its ID in the table `Event`.

To collect only the start and the end of each run, use this filter.

```text
SuperActivities!*[System[Provider[@Name='M.Super.Siem'] and EventID >= 100 and EventID <= 103]]
```

You can [test a filter](https://learn.microsoft.com/en-us/azure/azure-monitor/vm/data-collection-windows-events#filter-events-using-xpath-queries)
in an elevated PowerShell on the robot machine. The log name before `!` is a separate parameter.

```powershell
Get-WinEvent -LogName SuperActivities -FilterXPath "*[System[Provider[@Name='M.Super.Siem'] and EventID >= 100 and EventID <= 103]]"
```

## Splunk universal forwarder

Set the index in [inputs.conf](inputs.conf) and add the stanza to an app on each robot machine.
Then restart the forwarder. Since version 9.1 it runs with a
[limited account](https://help.splunk.com/en/data-management/forward-data/universal-forwarder-manual/10.0/install-the-universal-forwarder/install-a-windows-universal-forwarder).
Add that account to the local group **Event Log Readers**.

## Windows Event Forwarding

1. On each robot machine, add **NETWORK SERVICE** to the local group **Event Log
   Readers**. The forwarder uses this account and could not read the log otherwise. Restart the machine.
2. [Prepare the source computers and the collector](https://learn.microsoft.com/en-us/windows/win32/wec/setting-up-a-source-initiated-subscription).
3. On the collector, run `wecutil cs subscription.xml`. Check the
   connected machines with `wecutil gr SuperActivities`.

The events arrive in the log **ForwardedEvents** of the collector with their message.

## Find the programs that a job started

[job-processes.kql](job-processes.kql) joins the events of a run with
[`DeviceProcessEvents`](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-deviceprocessevents-table)
on the machine, the process ID of the executor and its creation time. It needs both tables
in one place. That can be [advanced hunting with a connected workspace](https://learn.microsoft.com/en-us/defender-xdr/advanced-hunting-microsoft-defender)
or a workspace that also receives the Defender tables.

Set the job ID in the first line. It is the line **Job** in the summary of an event and should be the
key of the job in Orchestrator, which has [not been checked on a Robot](../../docs/run-context.md#what-is-available).
Set a time range that contains the job. The query lists only programs that the executor started itself.

- `StartAndEndKnown` is false if the start or the end event of the job is missing. The job can still be
  running, or it was killed or suspended. The query then covers everything since the executor started or
  everything until now. If the executor also ran other jobs, the list contains their programs as well.
- For the programs that those started, use `InitiatingProcessParentId` and
  `InitiatingProcessParentCreationTime` in place of the two `InitiatingProcess` columns.
- A program that another process started for the workflow is missing. Examples are Office
  applications started through COM, scheduled tasks and services.
- The query compares the first 15 characters of the host name. Two machines that differ only
  after that can both match, although the process ID and its creation time must match as well.
