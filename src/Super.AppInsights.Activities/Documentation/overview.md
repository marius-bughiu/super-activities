This package sends each job to Azure Application Insights as one transaction. **Super
Initialize** enables it: the job is a request, each selected activity a dependency and
each fault an exception. **Track Event** sends a named event at a business step, with or
without automatic monitoring.

## Project setup

1. Install **M.Super.AppInsights.Activities** as a direct project dependency.
   It includes **M.Super.Extensions** as a dependency.
2. Copy the resource's connection string from **Overview** in the Azure portal.
   Supply it as `SUPER_APPINSIGHTS_CONNECTION_STRING` or
   `APPLICATIONINSIGHTS_CONNECTION_STRING` in the job environment. Both override
   the Studio **Connection string** setting. Check both Debug and Runtime.
   Keep **Capture arguments** off until you review the data.
3. For automatic monitoring, place **Super Initialize** first in every XAML entry
   point, including test cases. Under **Additional events** select **Activity
   hierarchy** and **Activity faults** for exact nesting and exceptions.
4. Check the Robot startup line for `status=Attached` and `AppInsights` in `sinks`.
   Query `requests` in Application Insights Logs. See the [fields and
   queries](telemetry-schema.md). For missing data, check [delivery counters and warnings](troubleshooting.md).

Version 1 sent one custom event per activity. After the upgrade and before you publish, set
**Legacy events** in Project Settings if queries still read those events. Jobs then send
both forms, which adds to ingestion cost. Version 3 will remove the setting. Also select the
two **Additional events** on every existing Super Initialize. Without them there are no
exceptions, and each job logs a `SUPER-D010` warning.

Set **Outbound HTTP** in Super Extensions for a forward proxy, custom trust
or a client certificate. Use **Check Super Connections** to test the ingestion
route. **Get Super Status** reads the last result without sending a request.

On short successful runs, expect the root and up to ten of the slowest other
activities. Nested `Sequence` activities are excluded by default. A fault or a
run lasting at least 30 seconds keeps all eligible activities within the configured
limits. For other selections, check **Volume policy** in Super Extensions.

The intended hosts are Studio Desktop and Robot. Validation covers UiPath CLI
project checks and in-process workflows with a local HTTP receiver. Live Studio,
Robot and Azure ingestion checks are pending.
