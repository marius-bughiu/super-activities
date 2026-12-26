Install **M.Super.Siem.Activities** directly in a Windows or cross-platform
project. The **Security Event Forwarder** then records selected workflow
actions, such as credential reads, web requests, mail and file changes, with
the job, process version, machine, user and outcome.

## Turn it on

1. Place **Super Initialize** first in the entry workflow. Under **Additional
   events**, select **Run lifecycle** and **Activity faults**.
2. Ask the operator of the Robot machine to set `SUPER_SIEM_ENABLED=true` and to
   set `SUPER_SIEM_FILE_DIRECTORY` to an absolute, private local folder. A
   workflow or project cannot set these values.
3. Use **Test Security Sink** to check that a record reaches the folder.

Each run writes its own files named `super-security-*.jsonl` with one JSON object
per line. A long or busy run and a resumed job start further files. Old files are
removed when a new one is created.

On Windows the operator can also turn on an event log. It links the alerts of an endpoint
product to the job that caused them. The
[event log guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md)
describes the setup.

The operator can also send the events to the Splunk HTTP Event Collector. **Send Splunk Event** then
sends business events to Splunk alone. See the
[Splunk guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md).
Microsoft Sentinel is another destination. See the
[Sentinel guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/sentinel.md).
A syslog receiver gets the events as JSON, CEF or LEEF. See the
[syslog guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/syslog.md).

**Forward Orchestrator Events** adds the audit and the job events of Orchestrator, for deployments without
Data Export. Run it in a separate process with its own identity, as the
[Orchestrator events guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md) describes.

## What the project decides

Under **Project Settings → Super Security Events**, change which activity types
count as security events and list the names that **Send Security Event** and
**Send Splunk Event** may record as properties. The operator can override both values.

## What stays out

Passwords, secrets, outputs and exception messages are never recorded. Input
values are left out unless the operator allows them. Display names and process
names are part of each record, so keep private data out of them.

Only runs with **Super Initialize** are covered, and a local administrator can
change the files. A step with **Continue on error** is recorded as `Closed` even if
it failed. Check the results on your own Robot before you rely on them.
The [security events guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md)
lists every setting, event and limit.
