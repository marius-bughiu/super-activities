# AI usage and budgets

Super counts the AI calls of each job, estimates what they cost in UiPath units and can stop a workflow before the
next call when a budget is used up. **The numbers are estimates by Super and not billing data.** UiPath's own report decides what
you pay. [Compare the two](#compare-with-uipaths-report) before you rely on a number.

## Turn it on

1. Install [M.Super.Governance.Activities](../src/Super.Governance.Activities) directly in the project.
2. Place **Super Initialize** first in the entry workflow.
3. Run the job. Application Insights, OpenTelemetry, the [security event files](security-events.md) and your own
   sinks [get the usage](#read-the-usage) if they are installed and on.

Counting is on and there is no budget. The [sample](../samples/ai-budget/README.md) shows a workflow that goes on
without AI after its budget is used up.

## What counts as an AI call

Super counts a call in two ways.

| Source | Examples | What Super knows |
| --- | --- | --- |
| A listed activity ends | GenAI Activities, Document Understanding, OpenAI and Azure OpenAI activities, **HTTP Request** to a known AI host | One call, its duration and the unit cost from the list |
| An activity or a workflow [reports a call](ai-audit-records.md) | **Write AI Audit Record**, `TryRecordAiCall`, the [MCP activities](mcp.md#follow-each-call), [Run Coding Agent](coding-agents.md#follow-each-run) | One call with the tokens, cost and duration that were reported |

One call is counted once. If a listed activity reports its own call, the report adds its tokens and cost to the call.
A report with the outcome **Blocked** and without usage is no call. A listed activity that reports nothing else before
it ends does not count either.

Each activity inside **MCP Client Scope** counts as one call of the kind `tool`, also **List MCP Tools**. It has no unit cost.
Do not add **Write AI Audit Record** for it, because that would be another call.

### Audit records for a listed activity

**Write AI Audit Record** does not say which step it describes, so Super has to find it. A record belongs to the last AI
step before it if all of this is true. Otherwise it is a call of its own.

- No other record has described that step.
- Both are of the same kind. A record with a **Tool** or an **Agent** and no **Model**, or with the operation `execute_tool` or
  `invoke_agent`, never describes a GenAI, model or document step. After a **Document Understanding** step set **Operation** to `document`, or the
  record counts as another call.
- Both are in the same branch, if a **Parallel** or **Parallel For Each** contains one of them.

Place the record after its step and before the next AI step. **One case stays wrong:** a GenAI or model step without a
record, then a model call that Super does not see, such as one in **Invoke Code**, and then the record of that call. Super takes the
record for that of the step, and the count is one too low. Add a record for the step too, or add the activity or
host of the other call to the [lists](#change-the-lists).

A listed activity counts when it fails or is canceled too, because the service may have done the work. An activity that
never started does not count. A step with retries inside counts once.

The [volume policy](volume-control.md) and [capture levels](capture-level.md) do not change the counts. Super
reads the URL of a request and the name of a started process only to compare them with the list. Neither is kept
or sent.

### The lists

The package contains two lists: [activities, connectors and agents](../src/Super.Governance.Activities/Data/ai-activities.json)
and [AI hosts](../src/Super.Governance.Activities/Data/llm-hosts.json). Each entry has a `source` and says in `verified`
whether we checked the name in the metadata of a released package or in the documentation of the provider.

These entries are **unverified**:

- **Connectors.** UiPath's GenAI Activities and the other connectors of Integration Service all use the activity type
  `ConnectorActivity`. Super reads the connector key from the design of the step, such as `uipath-uipath-airdk`
  for GenAI Activities. The format comes from
  [UiPath's public description](https://github.com/UiPath/skills/blob/main/skills/uipath-rpa/references/is-connector-xaml-guide.md),
  and the keys from the names of the pages in UiPath's documentation. We have not run such a step.
- **Preview packages.** `UiPath.Agentic.Activities`, `UiPath.AnthropicClaude.IntegrationService.Activities` and
  `UiPath.Bedrock.IntegrationService.Activities` have no stable release. Their type names can change.

**Run Job** and **Start Job** can start any process. They count only if you add the process name to `agents`.

### Unit costs

A unit cost is a fixed amount for each call. The lists have three costs, as UiPath publishes them on 2026-12-24.

| Call | AI Units (`AIU`, Flex plan) | Platform Units (`PLTU`, Unified plan) | Source |
| --- | --- | --- | --- |
| One GenAI activity | 1 | 0.2 | [GenAI Activities](https://docs.uipath.com/activities/other/latest/integration-service/uipath-uipath-airdk-about) |
| **Classify Document**, one page | 0.2 | 0.04 | Document Understanding with the [Flex](https://docs.uipath.com/document-understanding/automation-cloud/latest/user-guide/metering-charging-logic) and the [Unified](https://docs.uipath.com/document-understanding/automation-cloud/latest/user-guide/metering-and-charging-logic-unified-pricing) plan |
| **Extract Document Data**, one page | 1 | 0.2 | The same pages |

Super always shows both units. Read the one of your plan. A document with several pages costs more than Super
estimates, because the activity does not tell Super the number of pages. Extraction after classification and
generative validation have other prices too. The price of an agent depends on its model calls, so agents have no unit cost. Calls to a
model with your own subscription have none either.

### Change the lists

Set **AI catalog** in **Project Settings → Super AI Usage**. Your entries are added to the lists of the package and replace
entries with the same name. `null` stops counting an entry.

```json
{
  "activities": {
    "Contoso.Activities.AskModel": { "kind": "model", "units": { "AIU": 0.5 } },
    "Contoso.Activities.CallService": { "kind": "model", "hostIn": "Url" }
  },
  "connectors": { "uipath-uipath-airdk": { "kind": "genai", "units": { "AIU": 2 } } },
  "hosts": { "models.contoso.com": {}, "*.ai.contoso.com": {} },
  "agents": ["Invoice triage agent"]
}
```

- `activities` takes the full type name. A generic type ends with `` `1 ``. With `hostIn` a call counts only if this input has a
  URL of a listed host. `agentIn` does the same with a process name.
- `connectors` takes the connector key or the ID in `UiPathActivityTypeId` of the step.
- `kind` is `genai`, `document`, `model`, `agent` or `tool`. It only groups the numbers. `connector` is for an activity that takes
  its connector from the property in `connectorIn`. The entry of the connector then applies.
- `hosts` takes a host name with `*` and an optional port.

The [schema](telemetry/ai-usage/catalog/1.0.0.schema.json) describes the format. If the text cannot be read, Super
logs `SUPER-D033` and uses its own lists.

## Set a budget

Set **AI budget** in **Project Settings → Super AI Usage**, or as an [environment variable](#settings).

```json
{
  "job": { "calls": 20, "tokens": 100000, "units": { "AIU": 20 }, "cost": { "USD": 5 } },
  "process": { "calls": 500 }
}
```

`job` limits one job: all its workflows and [coded runs](coded-workflows.md) in the same Robot process together, and the parts
before and after a [suspension](workflow-attachment.md). `process` limits all jobs of the process on this
[machine and account](#budgets-of-a-process) for one day in UTC. Each measure is optional.
`tokens` and `cost` need calls that report them. The [schema](telemetry/ai-usage/budget/1.0.0.schema.json) has the details.

An isolated [Invoke Workflow File](https://docs.uipath.com/activities/other/latest/workflow/invoke-workflow-file) runs in another
Robot process, and a job that the workflow starts is another job. Each has a `job` total of its own. If the host supplies no job
key, each workflow instance and coded run has one too. A `process` budget covers all of these if they run the same process on the
same machine and account.

### When a budget is used up

**A budget stops a workflow at Get AI Usage Summary, at the MCP activities and at Run Coding Agent.** More activities that will ask for the
budget themselves are planned in
[#45](https://github.com/marius-bughiu/super-activities/issues/45).

| Step | What happens |
| --- | --- |
| **Get AI Usage Summary** with **Fail if a budget is used up** | It throws `Super.Extensions.AiBudgetExceededException`. Place it before each AI step to protect that step. |
| An activity inside [MCP Client Scope](mcp.md) | It throws the same exception before it sends anything. Its audit record has the outcome `blocked`. |
| [Run Coding Agent](coding-agents.md) | It throws the same exception and starts no agent. A run that has started goes on, also above the budget. |
| An AI activity of UiPath or another vendor | It runs. **Super cannot stop it.** |

Super also logs `SUPER-D032` and sends one [`ai.budget` event](telemetry/security/1.2.0.md#ai-budgets) for each budget and
job, in both cases. A suspension does not repeat it. A `process` budget is reported again on another day. The event is a security event: Application Insights and the
[security event files](security-events.md) get it, and the Windows event log if it takes
[all events](event-log.md).

Catch `Super.Extensions.AiBudgetExceededException` in a **Try Catch** to go on without AI. `Budget`, `Limit` and `Used`
say which limit it was. It is an application exception and not a business exception: nothing is wrong with the
transaction, and the item can succeed tomorrow or with a larger budget. Do not retry it in the same job.

- **A budget can be exceeded by one call.** Tokens and cost are known only after a call. Calls that run at the same time
  can add more.
- **A budget that cannot be read counts as used up.** The first three steps in the table then throw the exception with the budget
  `configuration`, and Super sends one `ai.budget` event with this name. The log has `SUPER-D033`. UiPath's activities still run.
- **A budget needs Super.** A job without Super Initialize or without this package has none. So does a job where the
  operator turned Super off.

### Budgets of an operator

The operator of a machine sets `Super.Governance.AiBudgetLimit` in the [machine file](machine-configuration.md) or
`SUPER_GOVERNANCE_AI_BUDGET_LIMIT` in the environment. The lowest limit of the machine file, the environment and the project
counts for each measure. A project can therefore set a lower budget and never a higher one. An asset or a project setting
with the operator's key is ignored. A [signed policy](signed-policy.md#settings-with-their-own-rule) can lower the limit for all robots.

As long as there is an operator's limit, **AI catalog** of the project can add entries but not change or remove those of the
package. The operator replaces entries with `Super.Governance.AiCatalogOverride`. The project's **Allowed extension types** cannot
turn the counter off either.

This is a limit for well-behaved projects and not a security boundary. A project can leave out this package or call a
model in **Invoke Code**. Use an [allow-list of packages](governance.md) and network rules against that.

### Budgets of a process

Super keeps the total of a process in a small file for each day, in `SuperActivities/AiUsage` under the local application
data folder of the Robot's account. The [file inventory](security/local-artifacts.md#ai-usage-of-a-process) lists its
permissions and size. A file has numbers and no names. The name of the
file is made from a digest of the process name. Files are deleted after seven days.

**This total is approximate:**

- It covers one machine and one account. Jobs on other Robots have their own total. For a limit across Robots divide it, or
  use Orchestrator to run the process on one machine.
- Processes with the same name in two folders or tenants share one total if they run on the same machine and account.
- A new day starts at 00:00 UTC. A call counts on the day when Super writes it.
- Several jobs can use the file at the same time without losing a call. A job adds its calls after each one, so two jobs can
  both make a last call.
- If a crash cut off the last line of the file, Super uses the line before it. If the folder cannot be used, the budget sees
  the calls of this workflow only. Both log `SUPER-D034`, and the job goes on.
- The account can change or delete the files.

If the file has no line that Super can read, nobody knows the total. Each `process` budget then **counts as used up** until the next
day in UTC, and `Used` shows the limit. The log has `SUPER-D034`. To start again at zero sooner, delete the damaged file.

Without a `process` budget Super writes no file.

## Read the usage

| Where | What |
| --- | --- |
| Job span in [OpenTelemetry](opentelemetry.md), request in [Application Insights](app-insights-transactions.md) | [`run.ai.*`](telemetry/1.2.0.md#run-summary), such as `run.ai.calls` and `run.ai.units.aiu` |
| Event `io.github.marius_bughiu.super.ai.usage` | The [whole document](telemetry/ai-usage/1.0.0.schema.json) after the first call, at most once a minute while the job runs and at the end. Each one has the totals so far. The last one of a run has `partial: false`, also if its numbers were already sent. |
| [Run summary](run-summary.md#ai-usage) | The same object in the field `ai`, with M.Super.Diagnostics.Activities |
| Event `ai.usage` in the [security event files](security-events.md), and in the event log or standard output with all events | The [same numbers](telemetry/security/1.2.0.md#ai-usage) as on the job span, at the end of a run that made AI calls |
| Workflow | [Get AI Usage Summary](../src/Super.Governance.Activities/Documentation/activities/GetAiUsageSummary.md) |

No text of a prompt or an answer, URL or display name is in the usage. The counts belong to one workflow instance or coded
run, and to one part of a suspended job. Add them up by job key. Only `budgets` has the total of the job.

This query for Application Insights gives the totals per process and day.

```kusto
requests
| where timestamp > ago(7d)
| extend calls = tolong(customDimensions["io.github.marius_bughiu.super.run.ai.calls"]),
         units = todouble(customDimensions["io.github.marius_bughiu.super.run.ai.units.aiu"])
| where calls > 0
| summarize jobs = count(), calls = sum(calls), estimatedUnits = sum(units)
    by process = cloud_RoleName, bin(timestamp, 1d)
```

`run.ai.duration_ms` is the sum of all calls. Calls at the same time count in full, so it can be longer than the job.

## Compare with UiPath's report

Do this once for each process whose numbers you want to use. We have **not** done it with a tenant yet. The
[check](robot-compatibility.md#verify-ai-usage-against-uipaths-report) lists what to record.

1. Choose a published process that uses AI, and a day in UTC on which nobody runs it from Studio. UiPath also charges for
   runs at design time, and Super on other machines may not be installed.
2. Run the process. Note the job keys and Super's `calls` and units for each job.
3. Wait. UiPath says that the usage of GenAI Activities can take
   [up to 12 hours](https://docs.uipath.com/activities/other/latest/integration-service/uipath-uipath-airdk-about) to appear.
4. Ask UiPath for the usage of the process with
   [Get Tenant Consumption By Process](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/get-tenant-consumption-by-process).
   The call needs a token of an account that may see the licenses of the tenant.

   ```http
   POST {accessURL}/lease_/api/usage/{organizationId}/tenants/consumption-by-process
   Authorization: Bearer {token}
   Content-Type: application/json

   { "tenantId": "{tenantId}", "startDate": 1798070400, "endDate": 1798156799, "processNameFilter": "Invoice import" }
   ```

   The dates are Unix time in seconds, and both ends are included. The example is 2026-12-24 in UTC. The answer has `runs` and
   `consumption` with a `unit` and a `quantity` for each process.
5. As a second source use the [UiPath CLI](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-platform-licenses). It has no view per process. The end date is not included.

   ```sh
   uip platform licenses consumables get --mode daily --tenant Training --unit AIU \
     --start-date 2026-12-24 --end-date 2026-12-25
   ```

6. Compare `runs` with Super's number of jobs and `quantity` with Super's units in the unit of your plan. Record both and
   the version of this package.

| Difference | Likely reason |
| --- | --- |
| UiPath has more runs | A run from Studio, another machine, or a job without Super Initialize |
| UiPath has more units with the same calls | Documents with several pages, or another price. Correct the unit cost in **AI catalog**. |
| UiPath has more calls | An activity that is not on the lists, or a call in **Invoke Code** or in an agent |
| Super has more units | Failed calls that UiPath did not charge, a connector with your own subscription, or a wrong unit cost |

## Settings

| Setting | Environment variable | Who | Meaning |
| --- | --- | --- | --- |
| `Super.Governance.AiBudget` | `SUPER_GOVERNANCE_AI_BUDGET` | Project | Budget as JSON or `asset:Name` |
| `Super.Governance.AiCatalog` | `SUPER_GOVERNANCE_AI_CATALOG` | Project | More entries for the lists as JSON or `asset:Name` |
| `Super.Governance.AiBudgetLimit` | `SUPER_GOVERNANCE_AI_BUDGET_LIMIT` | Operator only | Upper limit for the budget of every project |
| `Super.Governance.AiCatalogOverride` | `SUPER_GOVERNANCE_AI_CATALOG_OVERRIDE` | Operator only | Entries that replace those of the package and the project |
| `Super.Governance.AiUsageDirectory` | `SUPER_GOVERNANCE_AI_USAGE_DIRECTORY` | Operator only | Another local folder for the totals of a process |

Operator settings come from the environment of the Robot or the [machine file](machine-configuration.md). In the machine file
the JSON is a string:

```json
{ "Super.Governance.AiBudgetLimit": "{\"job\": {\"calls\": 50}, \"process\": {\"units\": {\"AIU\": 500}}}" }
```

To stop counting, exclude the extension with `SUPER_DISABLED_EXTENSIONS=Super.Governance.Activities.AiUsageExtension`. This also
removes every budget.

## For maintainers of Super packages

A Super package that makes AI calls depends on M.Super.Extensions only. Before each call it asks `SuperExtensions.EnsureAiBudget(context)`,
lets the exception pass, and reports the call with [`TryRecordAiCall`](ai-audit-records.md#record-a-call-in-code).
`SuperExtensions.ReadAiUsage(context)` returns the counts. Both do nothing if M.Super.Governance.Activities is not installed. They are
internal. The [MCP activities](../src/Super.Mcp.Activities/McpActivity.cs) are an example.

## Limits

- Super sees the activities of a workflow that runs Super Initialize. A workflow in its own instance needs its own.
- Super remembers the totals of the last 256 jobs in a process. This matters only to a service that hosts many jobs.
- In a [coded workflow](coded-workflows.md) only reported calls count. HTTP requests and jobs that it starts are not matched.
- A listed activity that ended before a late Super Initialize can be missed, and a request among them is not recognized.
- An agent or a child job that Super starts counts as one call. Its own calls are not visible here.
- The files of the process and the matching of connectors have not run on a Robot yet.
