# Respond to unexpected telemetry capture

Use this guide if workflow arguments may have reached Application Insights or a trace backend. An
upgrade or setting change affects future jobs. **Previously sent data stays at its destinations.**
Keep incident records private. Do not copy raw events, property names, credentials or customer
data into tickets or public reports.

## Contain the exposure

1. Identify the affected processes, package versions, execution modes, UTC time range, telemetry
   resources, workspaces and downstream exports. Include test runs and old deployments.
2. In Studio, clear **Project Settings → App Insights → Capture arguments** in both Debug
   and Runtime. In self-hosted code set `CaptureArguments = false`. Clear
   **Capture exception messages** on the same page. For the
   [OpenTelemetry exporter](opentelemetry.md#private-data) clear **Capture arguments**,
   **Capture exception messages** and **Send log messages**, and check the matching variables of the process. Check every
   installed extension and any host-level capture setting. Remove unneeded extensions. Review
   [what can leave a workflow](telemetry-capture.md), including free text.
3. Republish and deploy the corrected process. Check scheduled jobs and jobs that could resume
   on the old version. If you cannot stop capture promptly, pause affected runs. Inspect any
   local retry queues under your retention policy before reconnecting them.
4. Limit access to the data immediately. Treat possibly logged credentials as exposed. Have
   their owners revoke affected tokens and sessions where possible, issue replacement secrets,
   update the secret store or Orchestrator assets, restart consumers as needed and verify the
   old credentials no longer work. Check access and sign-in records for unexpected use. Follow
   your incident response process and [Microsoft's guidance on secrets](https://learn.microsoft.com/en-us/azure/security/fundamentals/secrets-best-practices).

## Count stored events without displaying arguments

In [App Insights 1.0.1](https://github.com/marius-bughiu/super-activities/blob/9346d2f/src/Super.AppInsights.Activities/AppInsightsSettings.cs),
automatic argument capture was off by default. When enabled, the package used `Arg.` as a
[property prefix](https://github.com/marius-bughiu/super-activities/blob/9346d2f/src/Super.AppInsights.Activities/AppInsightsActivityExtension.cs).
The default event name was `Activity`. Track Event was absent from that release.

Use **one** of the following queries per destination. Replace the sample times with the incident
window in UTC, including the start and excluding the end. Set the portal time range to cover it.
Replace `Activity` if the event name was customized. If unknown, remove that name filter and
account for unrelated events. The queries count stored rows with at least one matching property.
They do not read out its value or tell you whether it held a secret.

In **Application Insights → Logs**, scope the query to one affected resource.

```kusto
customEvents
| where timestamp >= datetime(2026-06-01T00:00:00Z) and timestamp < datetime(2026-06-02T00:00:00Z)
| where name == "Activity"
| project Keys = bag_keys(customDimensions)
| mv-apply K = Keys to typeof(string) on (where K startswith_cs "Arg." | take 1)
| summarize MatchingRows = count()
```

In **Log Analytics workspace → Logs**, use [AppEvents](https://learn.microsoft.com/en-us/azure/azure-monitor/reference/tables/appevents).
Replace the placeholder with the Application Insights component's full Azure resource ID.

```kusto
AppEvents
| where _ResourceId =~ "<component-resource-id>"
| where TimeGenerated >= datetime(2026-06-01T00:00:00Z) and TimeGenerated < datetime(2026-06-02T00:00:00Z)
| where Name == "Activity"
| project Keys = bag_keys(Properties)
| mv-apply K = Keys to typeof(string) on (where K startswith_cs "Arg." | take 1)
| summarize MatchingRows = count()
```

The [per-row expansion](https://learn.microsoft.com/en-us/kusto/query/mv-apply-operator) stops
at the first match so multiple arguments on one event count once. Zero rows cannot rule out
exposure. Check the time range, identity permissions, sampling, retention, delayed sends, other
event names and other sinks. These queries cover automatic argument properties of custom events only.

Version 2 also sends arguments with [dependencies](app-insights-transactions.md) and messages with exceptions.
Count dependencies with the same query on `dependencies` or `AppDependencies`, without the name filter and with
the prefix `io.github.marius_bughiu.super.activity.argument.` in place of `Arg.`. If **Capture exception messages**
was on, review the exceptions of the same jobs.

In a trace backend, look for span attributes that start with
`io.github.marius_bughiu.super.activity.argument.` and for `exception.message` on span events.
A failed span can also carry the message in its status. If **Send log messages** was on, also review the
[log records](logs.md#what-a-record-contains) of the same jobs. Their body is the text of a Log Message.
Include every collector on the way, its disk queue and its other destinations. Follow the backend's own
process to delete spans and log records.

## Restrict or remove existing data

- **Restrict access.** Review workspace and resource access, including inherited roles and group
  memberships. Give only authorized readers access to the affected table. If other teams need
  unrelated rows in the same table, consider [granular RBAC](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/granular-rbac-log-analytics)
  with workspace access control. Permissions add together. Remove broader grants that bypass the
  restriction and check effective access using a test reader through both the resource and
  [workspace](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/manage-access).
- **Remove rows only with authorization.** Coordinate evidence preservation and retention
  requirements first. The [Azure Monitor Delete Data API](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/delete-log-data)
  irreversibly marks **whole rows** as deleted. It does not erase individual fields or physically
  purge storage. Use the organization's privacy process for erasure requests.

For an approved deletion, the workspace operator should follow these steps.

1. Select the affected workspace and its `AppEvents` table, or `AppDependencies` or `AppExceptions`. Check the Analytics plan and the
   `Microsoft.OperationalInsights/workspaces/tables/deleteData/action` permission.
2. Prepare the narrowest supported column filters for the exact resource, time window and
   name. The API accepts structured filters. The KQL above cannot be submitted as a filter.
   Preview **only those exact predicates** in a workspace query ending with
   `| summarize MatchingRows = count()`. Compare with the affected count and confirm the scope
   independently. Equal counts alone do not prove the same rows matched. If the filters cannot
   isolate the intended rows, stop and restrict access.
3. Follow the [REST instructions](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/delete-log-data?tabs=rest)
   for that table. Limit requests to ten per hour per workspace. A 202 response acknowledges the
   request. Poll the returned `Azure-AsyncOperation` URL until success or failure. Verify
   `RecordCount` and rerun both counts with the same scope and time range.
4. Check for late arrivals. Review [long-term retention](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-retention-configure),
   exports, dashboards with cached results, downloaded data and any offline files separately.
   Keep only the approved incident evidence and verification results.

## Upgrade and verify

Check [published advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [releases](https://github.com/marius-bughiu/super-activities/releases) for exact package
IDs and fixed versions. A change on `main` does not identify a published fix. Until the matching
packages are available, keep capture off and use the mitigations above.

In Studio, open **Manage Packages → Project Dependencies**. Update the affected packages,
including any direct pin of **M.Super.Extensions**, and save. Check the requested and resolved
versions in [Explorer → Dependencies](https://docs.uipath.com/studio/standalone/2026.10/user-guide/managing-dependencies),
including transitive packages. Review the [extension migration](../README.md#how-super-finds-extensions)
and [App Insights configuration](app-insights-connection.md). Republish and confirm the new
process version is active in each environment. Use a synthetic job to check expected events
still arrive, then confirm the count for the test window is zero with capture off.

If you suspect a package defect, [report it privately](../SECURITY.md#report-a-vulnerability-privately).
