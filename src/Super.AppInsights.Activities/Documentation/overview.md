This package sends custom events to Azure Application Insights. **Super Initialize**
enables automatic activity completion events. **Track Event** sends a named event
at a business step, with or without automatic monitoring.

## Project setup

1. Install **M.Super.AppInsights.Activities** as a direct project dependency.
   It includes **M.Super.Extensions** as a dependency.
2. Copy the resource's connection string from **Overview** in the Azure portal.
   Supply it as `SUPER_APPINSIGHTS_CONNECTION_STRING` or
   `APPLICATIONINSIGHTS_CONNECTION_STRING` in the job environment. Both override
   the Studio **Connection string** setting. Check both Debug and Runtime.
   Keep **Capture arguments** off until you review the data.
3. For automatic monitoring, place **Super Initialize** first in every XAML entry
   point, including test cases. The default event name is `Activity`.
4. Check the Robot startup line for `status=Attached` and `AppInsights` in `sinks`.
   Query `customEvents` in Application Insights Logs. For missing events, check
   [delivery counters and warnings](troubleshooting.md).

Set **Outbound HTTP** in Super Extensions for a forward proxy, custom trust
or a client certificate. Use **Check Super Connections** to test the ingestion
route. **Get Super Status** reads the last result without sending a request.

On short successful runs, expect the root and up to ten of the slowest other
activities. Nested `Sequence` completions are excluded by default. A fault or a
run lasting at least 30 seconds keeps all eligible events within the configured
limits. For other selections, check **Volume policy** in Super Extensions.

The intended hosts are Studio Desktop and Robot. Validation covers UiPath CLI
project checks and in-process workflows with a local HTTP receiver. Live Studio,
Robot and Azure ingestion checks are pending.
