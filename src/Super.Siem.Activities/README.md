![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Siem.Activities

Record what a UiPath job did for your security team. The **Security Event
Forwarder** writes one JSON line for each credential read, web request, mail,
file change, started program, script, database command and AI call. Each line
names the job, process version, machine, user, step and outcome. A log collector
can send the files to your SIEM.

On Windows it can also write the start and end of each job to an event log. The
events contain the process ID and creation time of the executor. A query in your
endpoint product can then tell which job started a program.

The forwarder is off until the operator of the machine enables it. A workflow
cannot turn it on or choose where it writes. Passwords, secrets, outputs and
exception messages are never recorded. Input values are left out by default.

## Set it up

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   and install this package directly in a Windows or cross-platform project.
   NuGet restores M.Super.Extensions.
2. Place **Super Initialize** first in the entry workflow. Under **Additional
   events**, select **Run lifecycle** and **Activity faults**.
3. In the environment of the test Robot, set `SUPER_SIEM_ENABLED=true` and set
   `SUPER_SIEM_FILE_DIRECTORY` to an absolute, private local folder. Restart the Robot.
4. Run **Test Security Sink** after the initializer. **Delivered** is true when
   the test event is on disk.

Use **Send Security Event** for business decisions that matter to your security
team. Give each one a short fixed name, such as `AccessApproved`.

For the event log, an administrator runs `tools/Register-SuperEventLog.ps1` from
this package once on each machine and sets `SUPER_SIEM_EVENT_LOG_ENABLED=true`.
The [event log guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md)
lists the event IDs and describes the collection with Azure Monitor Agent, Splunk and
Windows Event Forwarding. It also covers standard output on Linux.

The forwarder can also send its events to the Splunk HTTP Event Collector, with a retry and an optional
check that they are indexed. **Send Splunk Event** adds business events for Splunk alone. The
[Splunk guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md)
has the setup for Splunk Enterprise and Splunk Cloud. It has not been tested with a real Splunk instance yet.

**Forward Orchestrator Events** sends the audit of the tenant or organization and the start and end of jobs from
Orchestrator to the same destinations. It remembers its position in an asset and moves on only after every destination
has confirmed the events. **Read Orchestrator Audit Events** and **Read Job Events** return them to a workflow. These
events name persons. The [Orchestrator events guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md)
describes the permissions, the personal data and the limits. It has not been tested with a live tenant yet.

For Microsoft Sentinel, an administrator deploys the template in `tools/sentinel` of this package. It creates a table with
one typed column for each field. The Robot then sends the events with its managed identity or as an
application. The [Sentinel guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/sentinel.md)
has the setup, the query functions and advice on costs. Nothing has been sent to a real workspace yet.

A SIEM that takes syslog gets the events over TLS, as JSON, CEF or LEEF. Set `SUPER_SIEM_SYSLOG_ADDRESS`, such as
`tls://siem.example.com:6514`. The [syslog guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/syslog.md)
has the tables of the keys and says what syslog cannot confirm. It has not been tested with a real receiver yet.

The [security events guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md)
lists the recorded activities and all settings. It explains how to allow selected
inputs, change the classification and collect the files. The
[record format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.2.0.md)
has a JSON schema and a compatibility policy.

## Know the limits

Only runs that start with **Super Initialize** are covered. The outcome `Closed` does
not prove that a step succeeded. A step with **Continue on error** hides its failure,
and HTTP Request has that option on by default. A project can remove events unless the
environment of the Robot overrides its settings. The Robot user can change or delete the
files and can fill the event log until older events are replaced. Collect the records
quickly and compare them with the jobs in Orchestrator to find gaps.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Siem.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
