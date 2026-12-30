# Your first App Insights workflow on NuGet 1.0.1

Start with a blank UiPath Studio project and synthetic data. You can check installation
and loading before deciding whether to send anything to Application Insights.

| What you installed | Project setting | Where to look |
| --- | --- | --- |
| NuGet 1.0.1 | **Instrumentation Key** | `Activity` in `customEvents` |
| [Built from this repository](../README.md#quick-start) | **Connection string** | Job in `requests` with the default settings |

The [offline Studio samples](../samples/README.md#choose-an-offline-sample) run without App Insights
or a service account. They use packages built from source in a separate project.

## Install in Studio

1. In a new Windows process, open [Manage Packages](https://docs.uipath.com/studio/standalone/latest/user-guide/managing-activities-packages).
   Enable **Official** for designer dependencies and a source that carries the Super packages,
   such as [nuget.org](https://api.nuget.org/v3/index.json). Follow your organization's feed policy.
2. Select **Include Prerelease** for the designer dependency. Install
   [M.Super.AppInsights.Activities 1.0.1](https://www.nuget.org/packages/M.Super.AppInsights.Activities/1.0.1)
   and save. Check the package ID and the [publisher](https://www.nuget.org/profiles/marius.bughiu).
   This restores [M.Super.Extensions 1.0.1](https://www.nuget.org/packages/M.Super.Extensions/1.0.1),
   which supplies **Super Initialize**. You can leave **M.Super.Activities** out.
3. Check that the Activities panel contains **Super Initialize** and that **Project Settings**
   includes **App Insights**. If restore fails on `System.Activities.ViewModels`, check the
   Official feed and prerelease filter. The published dependency starts at `1.0.0-20250625.2`.

## Check loading without Azure

1. Leave **App Insights → Instrumentation Key** blank and **Capture arguments** off in
   Debug and Runtime. Use a fresh project without other telemetry extensions.
2. In the main Sequence, put **Super Initialize** first, followed by a **Write Line**.
   Set its display name to `SuperSmoke` and its text to `"test"`.
3. Run the workflow. Look for `test` in Output. If the host surfaces warnings, look for
   `App Insights extension is DORMANT`. That warning confirms the extension loaded and
   found no key. In this state [the App Insights extension skips event delivery](https://github.com/marius-bughiu/super-activities/blob/9346d2f/src/Super.AppInsights.Activities/AppInsightsActivityExtension.cs).

Seeing `test` alone confirms the workflow ran. If the warning is missing, check the installed
versions, the active entry point, warning visibility and the Robot log for an extension load
failure. A successful install alone cannot confirm discovery. The `status=Attached` startup
line and **Track Event** activity belong to later source builds.

## Optional delivery check

Use an approved test resource. Sending telemetry can incur charges. Activity names and workflow
identifiers can leave the machine even with argument capture off. Keep the sample synthetic.

1. In the execution mode you will use, set **App Insights → Instrumentation Key** to the
   resource's connection string. The [1.0.1 setting](https://github.com/marius-bughiu/super-activities/blob/9346d2f/src/Super.AppInsights.Activities/AppInsightsDesignRegistration.cs)
   accepts a full connection string. Keep it out of version control, screenshots and issues.
2. Start a fresh run, then open **Logs** on that Application Insights resource. Use the
   [resource-scoped event table](https://learn.microsoft.com/azure/azure-monitor/app/data-model).
   This query returns a count only.

```kusto
customEvents
| where timestamp > ago(15m)
| where name == "Activity"
| where tostring(customDimensions.ActivityName) == "SuperSmoke"
| where tostring(customDimensions.State) == "Closed"
| summarize MatchingRows = count()
```

A positive count means a matching completion arrived. If it stays at zero, check the resource,
time window, exact display name and execution mode. Allow for ingestion delay and check the
Robot log for a dormant extension or flush warning. Clear the setting when you finish.

## Get help

See the [Studio and Robot evidence](robot-compatibility.md) for what has been tested.
For a [bug report](https://github.com/marius-bughiu/super-activities/issues/new?template=bug.yml),
include the package, Studio and Robot versions, project type, execution mode and the first check
that failed. Use synthetic steps and omit logs containing private data. Follow the
[private reporting process](../SECURITY.md#report-a-vulnerability-privately) for suspected vulnerabilities
and the [telemetry response guide](telemetry-remediation.md) for unexpected capture.
