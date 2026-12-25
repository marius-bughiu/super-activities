# Control mapping

This page shows which Super feature or setting can support a control in four common standards. Use it to
prepare for an audit of processes that run on UiPath Robots.

**This is not legal advice.** It is also not a certification or an attestation. Installing Super does not make a
system compliant. You and your auditor decide whether a control is met.

| Standard | Edition |
| --- | --- |
| SOC 2 | 2017 Trust Services Criteria with the revised points of focus of 2022 |
| ISO/IEC 27001 | 2022 with Amendment 1:2024 |
| NIST SP 800-53 | Revision 5, Release 5.2.0 |
| PCI DSS | 4.0.1 |

The editions and numbers were checked in **December 2026**. The descriptions are short summaries in our own words, so read
the standard for the exact requirement. The numbers for NIST come from
[its catalog](https://github.com/usnistgov/oscal-content/tree/main/nist.gov/SP800-53/rev5). The other three standards are not free
to read, so their numbers come from other public sources, such as [Microsoft's page on Requirement 10](https://learn.microsoft.com/en-us/entra/standards/pci-requirement-10).
Compare them with your own copy. New SOC 2 criteria are
[open for comments until 2027-01-15](https://www.journalofaccountancy.com/news/2026/oct/aicpa-proposes-improvements-to-soc-2-trust-services-criteria/)
and can change the numbers.

"Security events" means the [Security Event Forwarder](../security-events.md). It is off by default.

## SOC 2

| Criterion | In short | Super feature or setting | What is left for you |
| --- | --- | --- | --- |
| CC6.1 | Limit access to systems and data | Operator settings only from the environment and a protected [machine file](../machine-configuration.md). **Allowed extension types** limits the code that Super loads. | Accounts, roles and [folder permissions](host-hardening.md) |
| CC6.7 | Control how data leaves a system | Argument capture is off by default. The [redaction policy](../redaction-policy.md) filters values. **Outbound HTTP** sets the proxy, trusted certificates and TLS version. | Firewall rules, and a review of what you capture |
| CC6.8 | Keep unwanted software out | Super loads extensions only from direct dependencies. [`super deps audit`](../dependency-audit.md) finds known vulnerabilities and unsigned packages. Releases have a [signature and attestations](../../SECURITY.md#verify-a-release). | [Signed packages](host-hardening.md#super-h006) and approved feeds |
| CC7.2 | Watch systems for signs of trouble | Security events, [Application Insights](M.Super.AppInsights.Activities.md#data) or [OpenTelemetry](M.Super.OpenTelemetry.Activities.md#data) | Alert rules, and people who react |
| CC7.3 | Assess possible incidents | Job, trace and activity IDs in each security event. [Failure snapshots](../failure-snapshot.md) show what happened before an error. | Assessment and follow-up |
| CC8.1 | Control changes | [Get Job Provenance](../job-provenance.md) shows which package ran. [`super sbom`](../project-sbom.md) lists what a package contains. | Review and approval of changes |
| C1.1 | Protect confidential information | **More sensitive names**, **More sensitive types** and the redaction policy | Decide which data is confidential |
| C1.2 | Dispose of confidential information | `RetentionDays` and `MaxFiles` for [local files](local-artifacts.md), and **Clear Token Cache** | Deletion at each destination |

## ISO/IEC 27001

| Control | In short | Super feature or setting | What is left for you |
| --- | --- | --- | --- |
| A.8.15 | Record and protect logs, and look at them | Security events with time, user, machine, action and outcome | Collect, protect and review them. The files of the security events have no protection against changes. The [audit trail](../audit-trail.md) signs its records. |
| A.8.16 | Notice unusual behavior and act on it | Security events and telemetry. [Get Super Status](../diagnostics.md) and the run summary show lost events. | Alert rules, and people who react |

## NIST SP 800-53

| Control | In short | Super feature or setting | What is left for you |
| --- | --- | --- | --- |
| AU-2 | Decide which events to log | The [default events](../security-events.md#what-is-recorded) and `SUPER_SIEM_ACTIVITY_MAP` | Choose the events and review the choice |
| AU-3 | Say what happened, when, where, to what and by whom | The [fields](../telemetry/security/1.2.0.md#fields) of a security event | The user is a Robot account. Link it to a responsible person. |
| AU-3(3) | Keep personal data out of logs | Inputs are off by default. `SUPER_SIEM_PROPERTIES` lists the allowed business properties. | Keep personal data out of activity and process names |
| AU-4 | Provide enough storage | `SUPER_SIEM_FILE_MAX_FILES` | Disk space and storage in your SIEM |
| AU-5 | React when logging fails | The [codes](../security-events.md#delivery-and-failures) `SUPER-D008`, `SUPER-D009` and `SUPER-D014`. `SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE=true` fails a job that Super cannot observe. | Alert on the codes. The forwarder itself never stops a job. |
| AU-6 | Review and analyze logs | One JSON object per line with fixed names and a published [schema](../telemetry/security/1.2.0.schema.json) | Rules and reviews in your SIEM |
| AU-8 | Use reliable time stamps | UTC time with fractions of a second in `security.time` | Synchronize the clock of the machine |
| AU-9 | Protect logs | The operator chooses the directory. On Linux the files are private to the Robot account. | [Folder permissions](host-hardening.md#super-h013), and quick collection to another system |
| AU-9(3) | Protect logs with cryptography | The [audit trail](../audit-trail.md) signs a chain of the same records with a key in your key service. It is off by default. | Keys, storage that nobody can change, and regular checks with `super audit verify` |
| AU-10 | Prove who did something | The audit trail shows that the holder of the key signed the records and that nobody changed them since. **Code in the job can still write a false record.** | The link from a Robot account to a person, and the review of the processes |
| AU-11 | Keep logs long enough | `SUPER_SIEM_FILE_RETENTION_DAYS`, 7 by default | Long-term storage in your SIEM |
| AU-12 | Create the logs | `SUPER_SIEM_ENABLED` for each machine. The rule [SUPER-001](../governance.md#rules) and [`super verify`](../cli.md) find workflows without **Super Initialize**. | Install the package in every process and compare the records with the jobs in Orchestrator |

## PCI DSS

Requirement 10 covers logging and monitoring.

| Requirement | In short | Super feature or setting | What is left for you |
| --- | --- | --- | --- |
| 10.2.1 | Log the important events | Security events for credentials, files, programs, databases, web requests and mail | Logs of all other systems, and access to card data outside the Robot |
| 10.2.2 | Record who, what, when, where from, the result and the resource | `user.name`, `security.event`, `security.time`, `host.name`, `security.outcome` and the activity name. `SUPER_SIEM_CAPTURE_INPUTS=true` can add the name of an asset. | Check that the result means what you need. See [outcomes](../telemetry/security/1.2.0.md#outcomes). |
| 10.3.1 to 10.3.3 | Limit access to logs, protect them and back them up | The operator chooses the directory for the files | Permissions, and quick collection to a central server |
| 10.3.4 | Detect changes of logs | `super audit verify` finds a record that was changed, removed or reordered in the [audit trail](../audit-trail.md) | Run it on a schedule, and use storage that nobody can change |
| 10.4.1.1 | Review logs automatically | Fixed event names and a published schema | Rules in your SIEM |
| 10.5.1 | Keep logs for 12 months, 3 of them at hand | `SUPER_SIEM_FILE_RETENTION_DAYS`. **The default of 7 days does not meet this.** The files only bridge the time until collection. | Retention in your SIEM |
| 10.6.1 to 10.6.3 | Synchronize clocks | UTC time in each record, taken from the clock of the machine | Time synchronization |
| 10.7.2, 10.7.3 | Notice failed security controls and respond | The same codes as for AU-5, and the [run summary](../diagnostics.md#reading-the-log) | Alert on them and on machines that stop sending |

## Not verified

The [audit trail](../audit-trail.md) has not run against a live key service or live storage yet. See its
[open checks](../robot-compatibility.md#verify-the-audit-trail).
