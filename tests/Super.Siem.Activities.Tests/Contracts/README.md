# Orchestrator answers

These answers feed the mapping tests of the audit and job events. No tenant traffic was captured.

| File | Where the shape comes from |
| --- | --- |
| `jobs.json` | The published job list of [standalone 2025.10](https://docs.uipath.com/orchestrator/standalone/2025.10/api-guide/jobs-requests) and [Automation Cloud](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/jobs-requests). The times and keys are the published ones. We changed one state to `Stopped` and added the fields that the client selects and two arguments that must never be read. |
| `organization-audit.json` | The published answer of [standalone 2025.10](https://docs.uipath.com/orchestrator/standalone/2025.10/api-guide/get-audit-logs), [standalone 2026.10](https://docs.uipath.com/orchestrator/standalone/2026.10/api-guide/get-audit-logs) and [Automation Cloud](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/get-audit-logs). All three pages show the same one. |
| `unified-audit.json` | The published schema of the new audit pages in Automation Cloud, on the last page above, with made-up values |
| `tenant-audit.json` | UiPath publishes no example of `/odata/AuditLogs`. The names are those of the UiPath command line tool (`@uipath/orchestrator-tool` 1.208.1). The values are made up. |

The documentation does not show whether the versions differ in details. The
[live checks](../../../docs/robot-compatibility.md#verify-the-orchestrator-forwarder) replace these files with evidence.
Keep real identifiers, names and arguments out of this folder.
