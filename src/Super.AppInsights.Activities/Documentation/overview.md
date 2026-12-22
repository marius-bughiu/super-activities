This package sends custom events to Azure Application Insights. **Super Initialize**
enables automatic activity completion events. **Track Event** sends a named event
at a business step, with or without automatic monitoring.

## Project setup

1. Install **M.Super.AppInsights.Activities** as a direct project dependency.
   It includes **M.Super.Extensions** as a dependency.
2. Copy the resource's connection string from **Overview** in the Azure portal
   to **Project Settings → App Insights → Connection string**. Check both Debug
   and Runtime. Keep **Capture arguments** off until you review the data.
3. For automatic monitoring, place **Super Initialize** first in every XAML entry
   point, including test cases. The default event name is `Activity`.
4. Check the Robot log for connection warnings and query `customEvents` in
   Application Insights Logs.

The intended hosts are Studio Desktop and Robot. Validation covers UiPath CLI
project checks and in-process workflows with a local HTTP receiver. Live Studio,
Robot and Azure ingestion checks are pending.
