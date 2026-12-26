# Workbook, queries and alert rules for Application Insights

**M.Super.AppInsights.Activities** contains an Azure template in `tools/azure-monitor`. It adds query functions, a workbook and
three alert rules to the Log Analytics workspace of your Application Insights resource. They read the
[requests, dependencies and exceptions](app-insights-transactions.md) that the package sends, so nobody has to write the first
queries.

**Nobody has deployed the template or run the queries against a real workspace yet.** There is no engine for KQL in our tests.
CI [compares every name](#what-is-checked) in the queries with the telemetry conventions and compiles the template. The open checks are
[listed here](robot-compatibility.md#verify-the-application-insights-workbook).

## Set it up

You need the names of the Application Insights resource and of its workspace. The **Overview** page of the resource shows both.
You also need permission to change the resource group of the workspace, for example **Contributor**.

1. Unpack the NuGet package. `tools/azure-monitor` holds the
   [template](../src/Super.AppInsights.Activities/tools/azure-monitor/main.bicep) and its files. Use the version that your processes use.
2. Look at what a deployment would change. Run this from the folder:

   ```shell
   az deployment group what-if --resource-group rg-robots --template-file main.bicep --parameters workspaceName=log-robots appInsightsName=appi-robots
   ```

3. Replace `what-if` with `create` to deploy it.
4. Open the workspace in the portal, then **Workbooks**, and open **Super Activities** followed by the name of your resource.

The alert rules exist now, but **they are off** and notify nobody. [Turn them on](#alert-rules) when you know who gets the alerts.
You can deploy the template again at any time. It replaces the functions, the workbook and the rules, so save your own changes of the workbook under
another name. Use the same parameters each time. A parameter that you leave out goes back to its default.

### Without an Application Insights resource

`createResources=true` also creates the workspace and the resource. Use new names, because it sets the properties of resources
that exist.

| Parameter | Default | Meaning |
| --- | --- | --- |
| `location` | Region of the resource group | Region of everything that the template creates. For a workspace that exists, name its region. |
| `disableLocalAuth` | `true` | The resource accepts telemetry only with a Microsoft Entra identity. **The connection string alone is then not enough.** [Set the authentication](app-insights-connection.md#resources-with-local-authentication-disabled) on the Robots, or choose `false`. |
| `senderObjectIds` | None | Object IDs of the managed identities or service principals of the Robots. They get the role **Monitoring Metrics Publisher** on this resource. This needs permission to assign roles, for example **Owner**. |
| `dailyCapInGb` | 1 | The workspace [stops collecting](app-insights-transactions.md#daily-cap-and-throttling) after this amount until the next day. With the default volume policy, 1 GB is about 43,000 jobs of the [example](app-insights-transactions.md#example-1000-jobs). |
| `retentionInDays` | 90 | From 30 to 730. The first [90 days](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-retention-configure) of the Application Insights tables are free. |

## The workbook

| Section | Shows | Needs |
| --- | --- | --- |
| **Jobs** | Results over time, jobs and failures by process, and the share of failed jobs by process and robot | Nothing more |
| **Failures** | Failed jobs with the activity where the exception started, and exceptions by activity and [workflow file of the run](#query-functions) | [Activity faults](app-insights-transactions.md#look-at-a-first-job) on Super Initialize |
| **Slowest activities** | Types and names by 95th percentile, without containers such as Sequence | Nothing more |
| **Queue items** | Finished items, failures and the share within your target time, by queue | [Link Trace From Item](trace-context.md#connect-queue-items) |
| **Transactions** | Results of Set Transaction Status by process | [M.Super.Diagnostics.Activities](run-summary.md#transactions) |

At the top choose the time range, the Application Insights resource, the processes and the target for a queue item in seconds. The
target is your own number. The workbook does not know an agreement that you have for a queue.

A process is the cloud role name of the data. If the variable `APPLICATIONINSIGHTS_CLOUD_ROLE_NAME` is set on the Robots, all
processes have that name.

## Query functions

Call a function in **Logs** of the **workspace**. The functions have no time limit of their own, so choose the time range first. In the portal this is the
picker above the query, and with the Azure CLI it is `--timespan`.

| Function | One row for each |
| --- | --- |
| `SuperRuns(component)` | Request. A job that pauses has several. |
| `SuperJobs(component)` | Job, with its result, run time and number of parts. Follows the rules to [count jobs](telemetry/1.2.0.md#count-jobs). |
| `SuperActivities(component)` | Activity or custom span that was sent |
| `SuperFaults(component)` | Exception, with its activity, the workflow file of the run and whether it was handled |
| `SuperQueueItems(component)` | Container in which Link Trace From Item ran |
| `SuperFailedJobs(component)` | Failed job, with the exception that ended it |
| `SuperJobTimeline(job, component)` | Item that one job sent, in the order of time |
| `SuperActivityDurations(component)` | Activity by process, with its median and 95th percentile |
| `SuperErrorRate(component)` | Process, computer and robot, with the share of failed jobs |
| `SuperSilentProcesses(processes, since, component)` | Process of your list without the end of a job after a time |
| `SuperLegacyActivities(eventname, component)` | Automatic event of an activity. **Needs Legacy events.** |

`component` is the name of the Application Insights resource and always optional. Without it a function reads all resources that write to the workspace.
For example, this shows the failed jobs of one resource:

```kusto
SuperFailedJobs("appi-robots")
| project EndTime, Process, Job, ExceptionType, Activity, WorkflowFile
| top 20 by EndTime desc
```

This shows what one job did. The value is the job key from Orchestrator:

```kusto
SuperJobTimeline("813bc423-dc95-4196-9094-f0dca4d57a4e")
```

- **`TimeGenerated` is the start** of a job or activity, and `EndTime` is the end. The time range selects by the start.
- **Failures.** A handled exception does not make a job fail. `ExceptionType` is the type of the exception that ended the job. If there was none, or if
  the job [recorded no exceptions](app-insights-transactions.md#look-at-a-first-job), it is the result, such as `Terminated` after **Terminate Workflow** or `Faulted`.
  The other columns of the exception are then empty. Select **Activity faults** on Super Initialize to record exceptions.
- **Jobs without a request.** A job sends its request at its end or before a pause. If its [caller does not record the trace](app-insights-transactions.md#callers),
  the job sends events only. The workbook, the alert rules and `SuperFailedJobs` then do not know the job, also if it fails.
  `SuperJobTimeline` still shows the events that name the job.
- **Events in the timeline.** `SuperJobTimeline` finds an event by its job key. Track Event and the legacy events send this key only with
  [Use versioned dimensions](telemetry/1.2.0.md#reading-the-tables). An event without it appears if something else from the job has the same trace, or if
  the trace ID [comes from the job key](trace-context.md#use-the-job-key). It can then belong to another job in this trace.
- **`WorkflowFile` is the file of the run**, such as `Main.xaml`. If the exception started in a file that **Invoke Workflow File** called
  in the same run, the column still has the file of the run. Use the name of the activity to find the place.
- **Durations.** By default a short successful job sends [its slowest activities only](volume-control.md). The percentiles are
  therefore higher than those of all activities. If a job paused during an activity, only the time after the pause counts.
- **Queue items.** If a job pauses or stops during an item, the item has the state `Executing` and only the time until then. Super does not
  know its whole time, so the workbook leaves it out. If **Link Trace From Item** runs after the pause, the time before it is missing.
- **Unfinished** is a job that paused and has not sent its last part, or that Super could not follow to its end.
- **Isolated workflows.** `SuperJobs` counts the workflow instance in which the job started, because it can handle the failure of an isolated
  workflow. [Give the isolated workflow the trace context](trace-context.md#start-an-isolated-or-separate-workflow) of its caller. While the
  caller runs, the job is then **Unfinished**. This also needs a trace ID that comes from the job key, which is the default.
  Without both, `SuperJobs` takes the instance with the earliest start. Until the request of the caller arrives, that can be the
  isolated workflow, so **a job that still runs can show a failure and raise an alert**. An exception that leaves an isolated workflow counts as not
  handled, also if the caller handles it. `SuperFailedJobs` shows it only if the job failed with an exception of the same type.

### Queries on legacy events

Only `SuperLegacyActivities` needs the event per activity of version 1. It returns rows while
[Legacy events](app-insights-transactions.md#move-from-the-events-of-version-1) is on, with and without **Use versioned dimensions**. It also reads
events that version 1 sent. All other functions, the workbook and the alert rules work without this setting and return
nothing for version 1. If you changed **Event name**, give it as the first value. Here `TimeGenerated` is the end of the activity.

```kusto
SuperLegacyActivities("Activity", "appi-robots")
| summarize Samples = count(), Faulted = countif(State == "Faulted"), P95Ms = percentile(DurationMs, 95) by Process, ActivityType
| order by P95Ms desc
```

## Alert rules

| Rule | Raises an alert | Severity |
| --- | --- | --- |
| `super-failed-jobs` | At least `failedJobs` jobs of one process failed and ended in the last hour. The default is 3. | 2, warning |
| `super-silent-processes` | A process in `expectedProcesses` did not end a job in the last `silenceInHours` hours. The default is 26. | 1, error |
| `super-daily-cap` | The workspace reached its daily cap. New data is lost until the reset, and the other two rules are blind. | 1, error |

Create an [action group](https://learn.microsoft.com/en-us/azure/azure-monitor/alerts/action-groups) with the people or the system
to notify, and deploy the template again:

```shell
az deployment group create --resource-group rg-robots --template-file main.bicep --parameters workspaceName=log-robots appInsightsName=appi-robots enableAlerts=true "actionGroupIds=['/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-robots/providers/Microsoft.Insights/actionGroups/robot-team']" "expectedProcesses=['Invoice_Dispatcher','Invoice_Performer']"
```

Without `actionGroupIds` an alert is visible under **Monitor → Alerts** only. The names in `expectedProcesses` are cloud role names. This query lists them:

```kusto
SuperRuns()
| distinct Process
```

Read these limits before you rely on a rule:

- **A process that runs once a day** never has three failed jobs in an hour. Set `failedJobs=1` if every failure matters.
- **A log alert rule reads [at most two days](https://learn.microsoft.com/en-us/azure/azure-monitor/alerts/alerts-create-log-alert-rule).** So `silenceInHours` is 47 at most, and a job
  that started more than two days ago is not seen. Leave out a process that runs less often than every second day. A process that
  rests at the weekend raises an alert then. An [alert processing rule](https://learn.microsoft.com/en-us/azure/azure-monitor/alerts/alerts-processing-rules) can mute it.
- **Silence has several causes.** The schedule, the Robot, the network, the settings of the package and the daily cap can all stop
  the data. A job whose [caller does not record its trace](app-insights-transactions.md#callers) sends no request either. Orchestrator knows whether the job ran.
- **Delay.** The rules run every 15 minutes, and Azure needs some minutes to store the data. An alert is no replacement for error
  handling in the workflow.
- **The rules run with the permissions** of the person who [deployed them last](https://learn.microsoft.com/en-us/azure/azure-monitor/alerts/alerts-create-log-alert-rule#configure-alert-rule-details).

### Cost

- **Alert rules.** Azure bills each rule that is on, for each month. In the [price list](https://learn.microsoft.com/en-us/rest/api/cost-management/retail-prices/azure-retail-prices)
  for East US on 2026-12-26 a log alert rule that runs every 15 minutes costs 0.50 USD, and each further process in its result 0.05 USD. All three rules
  cost 1.50 USD for one process. Azure does [not bill a rule that is off](https://azure.microsoft.com/en-us/pricing/details/monitor/). Notifications by text message or phone cost extra.
- **Data.** The functions, the workbook and the rules store no data. The telemetry itself is
  [billed by size](app-insights-transactions.md#volume-and-cost). Queries on it are free in the default plan of these tables.
- **Your region and contract** have other prices.

## Private data

The template sends nothing to anyone but your own Azure subscription. The workbook and the functions show what the package sent, such as the names of
processes, computers, robots and activities. Exception messages are there only if you turned on
[Capture exception messages](app-insights-transactions.md#private-data). Whoever can read the workspace can read all of it.
An alert contains the name of the process, and its action group sends it to the receivers.

## What is checked

[templates.py](../tools/appinsights/templates.py) runs for each pull request. It compares

- each table and column with the columns that Microsoft documents,
- each dimension with the [telemetry conventions](telemetry/1.2.0.md) and with the [fields that the package sends](security/M.Super.AppInsights.Activities.md#data),
  which a test compares with the output of the exporter,
- each function, parameter and column that another query, the workbook or this page uses.

It also compiles the template with Bicep, and a warning fails the job. It does not find a wrong type or a wrong result, because it does not run
the queries. [Tests](../tools/appinsights/test_templates.py) run only `SuperJobs`, `SuperFailedJobs`, `SuperJobTimeline` and two queries of the workbook, with
a small model of their operators in Python. They check the rules for pauses, isolated workflows and jobs without a request, and not whether Azure accepts the queries.
To repeat the first part, run `python3 -B tools/appinsights/templates.py` from the repository root.

Each function names the version of the conventions that it targets, now 1.2.0. A later version with the same major number keeps
the names, so the queries keep working.
