# Detection rules for the security events of UiPath jobs

These rules find suspicious actions in the [security events](../docs/security-events.md) of robots, in the
[audit and job events](../docs/orchestrator-events.md) of Orchestrator and in the records of
[`super guard`](../docs/agent-guard.md) and the [audit trail](../docs/audit-trail.md). They also find jobs and robots that
send no events. The folder is not part of a NuGet package. The rules need version 1.2.0 of the
[record format](../docs/telemetry/security/1.2.0.md).

| Folder | Content |
| --- | --- |
| [sigma](sigma) | Rules in [Sigma](https://sigmahq.io/), a format that you can convert for many SIEMs |
| [pipelines](pipelines) | Field names and table or index for the conversion of the Sigma rules |
| [sentinel](sentinel) | Queries in KQL and a template that installs them as analytics rules |
| [splunk](splunk) | An add-on with field names and saved searches in SPL |
| [samples](samples) | Records that each rule must find and records that it must not find |

**What was checked.** Tests run each Sigma rule against its samples with [a small evaluator](../tools/siem/sigma.py) and compare
every field, event and column with the record format and the table. Short copies of the logic of five queries check that their samples have the
expected result. CI compiles the Azure template. **No KQL and no SPL query has been
run**, because that needs Microsoft Sentinel or Splunk. The rules have not been converted with the Sigma tools, and nobody has used one with a
real tenant. The status of each rule is therefore `experimental`. The [open checks](../docs/robot-compatibility.md#verify-the-detection-rules)
are listed.

## Rules in Sigma

Each file says what the rule finds, what to do, which events it needs, its false positives and, where one fits, the technique of
[MITRE ATT&CK](https://attack.mitre.org/).

| Rule | Finds | Level | ATT&CK |
| --- | --- | --- | --- |
| [Job started from Studio or the command line](sigma/orchestrator_job_started_from_studio_or_command_line.yml) | A job in Orchestrator that no trigger, queue or Orchestrator page started | Low | |
| [Role changed](sigma/orchestrator_role_changed.yml) | A change of a role or of the roles of a user | Medium | T1098.003 |
| [User added](sigma/orchestrator_user_added.yml) | A new or imported user | Low | T1136.003 |
| [Credential store changed](sigma/orchestrator_credential_store_changed.yml) | A change of the store that holds the secrets of the robots | High | |
| [Webhook changed](sigma/orchestrator_webhook_changed.yml) | A webhook that sends events of the tenant elsewhere | Medium | T1567.004 |
| [Many deletions](sigma/mr_orchestrator_mass_deletion.yml) | At least 10 deletions by one user in 10 minutes | High | T1485 |
| [Many credentials in one job](sigma/mr_robot_many_credentials_in_one_job.yml) | At least 10 different credentials, assets or secrets in one job within one hour | Medium | T1555.006 |
| [Repeated credential failures](sigma/mr_robot_repeated_credential_failures.yml) | At least 5 failed reads by one process on one machine in 10 minutes | Medium | T1555.006 |
| [PowerShell](sigma/robot_powershell_invoked.yml) | A step that ran PowerShell | Low | T1059.001 |
| [Policy refused](sigma/policy_document_rejected.yml) | A [signed policy](../docs/signed-policy.md) that was changed, is foreign or is an old one | High | T1685 |
| [Policy not enforced](sigma/policy_not_enforced.yml) | A job without the policy, or without an extension that the policy requires | Medium | T1685 |
| [Audit records lost](sigma/audit_records_lost.yml) | A gap or an early end of the audit trail | Medium | |
| [Agent command denied](sigma/agent_command_denied.yml) | A `uip` command of a coding agent that `super guard` denied | Low | |
| [AI call blocked](sigma/ai_call_blocked.yml) | An AI call that the workflow reported as blocked | Low | |

T1685 is the number of "Disable or Modify Tools" since ATT&CK v19. It was T1562.001 before.

The names of components, actions and job sources are not in UiPath's guides in this form. They come from
[a UiPath article on the audit table](https://forum.uipath.com/t/what-do-the-numbers-in-the-action-component-and-userid-columns-of-the-uipath-auditlogs-table-represent/799782)
and from [UiPath's TypeScript SDK](https://uipath.github.io/uipath-typescript/api/enumerations/JobSourceType). Compare them with a
record of your tenant before you rely on a rule.

### Convert the rules

The [Sigma command line tool](https://github.com/SigmaHQ/sigma-cli) writes the queries. Change the index in
[splunk.yml](pipelines/splunk.yml) first if yours is not `rpa_security`.

```sh
sigma plugin install splunk
sigma convert -t splunk -p detections/pipelines/splunk.yml detections/sigma

sigma plugin install kusto
sigma convert -t kusto -p detections/pipelines/sentinel.yml detections/sigma/orchestrator_role_changed.yml
```

- The three files that start with `mr_` count events. The Kusto plugin has no conversion for them, so [sentinel](sentinel) has
  a query for each. The pipeline also changes the comparison of booleans, because the plugin writes the one for text. The Splunk plugin counts them in fixed periods, so it can miss events on both sides of a border.
- The rules for the audit trail and the coding agent need files that Super does not send to a SIEM. Collect them first.
- The rules contain the full field names of the records. For another SIEM, map them to its field names as
  [sentinel.yml](pipelines/sentinel.yml) does.

## Queries for Sentinel and Splunk

Sigma cannot say that an event is missing or that a value is new. These queries do. Both products have the same five.

### Jobs without security events

[jobs_without_security_events.kql](sentinel/jobs_without_security_events.kql) lists jobs that Orchestrator reports as started and ended and that have
no event of the Security Event Forwarder with the same job key.

- **Needs** the job events of [Forward Orchestrator Events](../docs/orchestrator-events.md) for each folder, and the forwarder on every robot.
- **False positives:** processes without **Super Initialize**, agents, API workflows and other jobs without an executor of yours, and jobs of
  machines that you left out on purpose. Also jobs without any recorded action, if **Super Initialize** does not request **Run lifecycle**
  under **Additional events**.
- **Not found:** jobs that started more than 13 days before the query runs, and jobs of a folder without job events. If the forwarding from
  Orchestrator was away for longer than that, the older jobs are not checked. A job with only some of its events counts as covered.
- **What to do:** Check that the process starts with **Super Initialize**, that it requests **Run lifecycle** and that the forwarder is on. The
  [analyzer rules](../docs/governance.md) find such projects before they are published. Leave out folders that are not covered.

### Robots that went quiet

[silent_robot.kql](sentinel/silent_robot.kql) lists machines that sent events in the last 14 days and sent none in the last 24 hours, although
at least three jobs started there. Windows shortens a machine name to 15 characters in the events of the robot. The query uses the short name
only if it finds no events under the full one.

- **Needs** the same two sources.
- **False positives:** a machine that now runs only processes without **Super Initialize**, or without **Run lifecycle** and any recorded action,
  and an outage between the machine and the SIEM.
- **Not found:** one of several Windows machines whose names have the same first 15 characters, while another one sends events. Also a
  machine that sent no event in the last 14 days.
- **What to do:** Compare the settings of the machine with another one, and read the Robot log for `SUPER-D009` and `SUPER-D014`. If somebody
  turned the forwarder off, find out who, and take the records from the [local files](../docs/security-events.md#read-the-files).

### A credential for the first time

[new_credential_for_process.kql](sentinel/new_credential_for_process.kql) lists a credential, an asset or a secret that a process did not read
in the last 14 days. The same name in another folder is another asset. ATT&CK T1555.006.

- **Needs** `SUPER_SIEM_CAPTURE_INPUTS=true`, because the name is otherwise not in the record.
- **False positives:** a new version of the process, a process that was added to another folder, and a process that runs less often than every
  14 days. A process without earlier reads gives no result.
- **Not found:** a name that the process has read before in another folder, if neither the step nor **Folder name** of **Super Initialize**
  names the folder.
- **What to do:** Compare the time with the last release. If there was none, look at the job and at who started it.

### A web host for the first time

[new_web_host_for_process.kql](sentinel/new_web_host_for_process.kql) lists a host that a process did not call in the last 14 days.

- **Needs** `SUPER_SIEM_CAPTURE_INPUTS=true` and an [activity rule](../docs/security-events.md#record-selected-inputs) that allows
  `RequestUrl` of **HTTP Request**. Read there what a URL can contain first. Requests from code, scripts and a browser are not visible.
- **False positives:** a new version of the process, and services with changing host names.
- **What to do:** Check who owns the host. If nobody knows it, stop the process and look for its credential reads in the same job.

### A machine for the first time

[new_machine_for_process.kql](sentinel/new_machine_for_process.kql) lists a machine on which a process did not start in the last 14 days,
although it started at least five times elsewhere.

- **Needs** the job events of Orchestrator.
- **False positives:** new machines, and elastic robots whose machines get a new name each time.
- **What to do:** Check who changed the folder, the machine template or the trigger.

Sentinel also has the counting rules, with the false positives and steps of their Sigma files:
[mass_deletion.kql](sentinel/mass_deletion.kql), [many_credentials_in_one_job.kql](sentinel/many_credentials_in_one_job.kql) and
[repeated_credential_failures.kql](sentinel/repeated_credential_failures.kql). The second one looks at one day instead of one hour, and the same name
in two folders counts twice.

### Install them in Microsoft Sentinel

You need the table `SuperSecurity_CL` from the [Sentinel guide](../docs/sentinel.md#set-it-up) and the permission to write analytics
rules, for example the role **Microsoft Sentinel Contributor**. Events that arrive through the event log are in the table `Event`, and
events from a [syslog receiver](../docs/syslog.md) are in another table. Both need other queries.

1. Open each query in the logs of the workspace and select the last 14 days. Change the limits in its first lines if necessary.
2. Deploy the template from this folder:

   ```sh
   az deployment group create --resource-group rg-security --template-file sentinel/rules.bicep --parameters workspaceName=log-security
   ```

3. The rules are off. Turn on the ones that fit in the list of analytics rules, or deploy again with `enabled=true`. A deployment
   sets every rule again and replaces your changes in the portal. Without `enabled=true` it also turns the rules off.

The rules run every hour, and the one for quiet robots once a day. The hourly ones look at the time of arrival, because Orchestrator events come
later than the action. An event that arrives twice can cause a second alert.

### Install them in Splunk

For Splunk Enterprise:

1. If your index is not `rpa_security`, create `splunk/local/macros.conf` with your own definition of `super_security`.
2. Copy the folder `splunk` to `$SPLUNK_HOME/etc/apps/super_activities_detections` on the search head and restart Splunk. If a universal
   forwarder reads the files, the indexers or heavy forwarders need the folder too, because they read the time of an event.

For Splunk Cloud:

1. Copy the folder `splunk` to a new folder `super_activities_detections`. This is the ID in `app.conf`. If your index is not `rpa_security`,
   change the definition in its file `default/macros.conf`. Splunk
   [refuses an app with a folder `local`](https://dev.splunk.com/enterprise/reference/appinspect/appinspectcheck/), so do not create one.
2. Pack it with `tar -czf super_activities_detections.tar.gz super_activities_detections` and upload the archive as a private app.

In both, the searches are off. Run each one for the last 14 days under **Searches, reports, and alerts**, then turn it on.

[props.conf](splunk/default/props.conf) gives the records from the HTTP Event Collector and from the files the
[short names](../docs/splunk.md#field-names) of the collector, also `src` and `dest`, and more names for the audit and the inputs. Messages from
a [syslog receiver](../docs/syslog.md) have another form and need their own field extraction. The searches use the source type `super:security`.
An alert appears under **Triggered Alerts**. Add an action if you want a message.

## Not included

- Rules for Elastic and Google SecOps. We cannot test them, and the fields need a mapping first. Sigma has a plugin for each.
- Rules for new external applications, API keys and sign-in settings. The audit of the organization reports them, but we found
  no list of the names that it uses.
- A rule for jobs outside their schedule, because the events do not contain the schedule.
- Parsers for UiPath's Data Export, dashboards, a workbook and tags for Splunk's Common Information Model.

[#22](https://github.com/marius-bughiu/super-activities/issues/22) keeps this list.

## Change a rule

1. Edit the rule and its file in [samples](samples). A sample has complete records in `match` and `no_match`. For the native queries, `now` is the
   time at which the query runs, each record arrives at its own time, and `expected` is the job, machine, host or asset in the result.
   To load the samples into Sentinel or Splunk, follow [these steps](../docs/robot-compatibility.md#verify-the-detection-rules).
2. Run the tests from the root of the repository. They need Python 3 and [yq](https://github.com/mikefarah/yq) version 4.

   ```sh
   python3 -B -m unittest discover tools/siem
   ```
