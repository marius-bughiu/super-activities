# Orchestrator response fixtures

The contract tests replay two pages per deployment. These are sanitized,
reduced examples based on UiPath's published [Automation Cloud](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/jobs-requests)
and [standalone](https://docs.uipath.com/orchestrator/standalone/2025.10/api-guide/jobs-requests)
responses. We retained the OData envelope and job field types and supplied
test values and page boundaries. The test server also simulates short pages,
concurrent changes and throttling. No tenant traffic or production logs were captured.

Keep these fixtures free of request headers, real identifiers, names, workflow
arguments and diagnostic text. See the [integration checklist](../../../docs/orchestrator.md)
for the separate live evidence required by issue #130.
