# Read job traces with super trace and super mcp

`super trace` shows what a job did and why it failed. It reads the telemetry that Super already sent, or the
[failure snapshots](failure-snapshot.md) in a folder. `super mcp` offers the same three views to a coding agent.
Both only read. They need the .NET 10 tool [`M.Super.Cli`](cli.md#try-one-project), which is unreleased.

| Command | MCP tool | Shows |
| --- | --- | --- |
| `super trace failure` | `failure_context` | The faults with exception, activity, file and IdRef, and the last activities before the fault |
| `super trace get` | `get_job_trace` | The activities with states and durations, and the faults |
| `super trace slowest` | `slowest_activities` | The activities that took the longest themselves |

## Look at a failed job

Copy the job key, a GUID, from the job in Orchestrator. Name where the traces are and the folder of the project.

```sh
super trace failure --job-key 813bc423-dc95-4196-9094-f0dca4d57a4e \
  --backend snapshots --source ./snapshots --project ./InvoiceRobot
```

This is the start of the output for a [synthetic snapshot](../tests/Super.Cli.Tests/Data/trace). Causes, values, the activities before the fault and notes follow:

```text
InvoiceRobot 1.4.0  813bc423-dc95-4196-9094-f0dca4d57a4e
Faulted  2026-12-01 08:30:00.000Z  -  6 activities found

System.InvalidOperationException  not handled
  Message    The total of the invoice does not match. Password=[redacted];
  Activity   Check invoice total (System.Activities.Statements.Throw)
  File       Workflows/Post.xaml:8
  IdRef      Throw_1
  Basis      confirmed. The run recorded this IdRef, and one activity of the project fits.
  Breakpoint workflowFile=Workflows/Post.xaml,activityIdRef=Throw_1
  Path       Main > Process invoices > Post invoice > Post one invoice > Check invoice total
```

You can try it in this repository with `--source tests/Super.Cli.Tests/Data/trace/snapshots` and
`--project tests/Super.Cli.Tests/Data/trace/project`.

## Choose where the traces are

| `--backend` | `--source` | Has the IdRef |
| --- | --- | --- |
| `appinsights` | Application ID of the resource | No |
| `loganalytics` | Workspace ID | No |
| `tempo` | Address of Grafana Tempo | No |
| `jaeger` | Address of the Jaeger query service, for example `http://localhost:16686` | No |
| `snapshots` | A local folder | If the runtime kept it |

Instead of the options you can set `SUPER_TRACE_BACKEND` and `SUPER_TRACE_SOURCE`. `super trace --help` lists all options.
The commands use the [HTTP profile](outbound-http.md) of the process, so a proxy or a private certificate authority works as
in `super jobs`.

The job must have run with [Super Initialize](workflow-attachment.md). Exception messages, arguments and the exceptions
themselves are only there if the run recorded them. Select **Activity faults** under **Additional events** to get the
exceptions. See [events](workflow-events.md) and [capture](telemetry-capture.md).

### Application Insights and Log Analytics

1. Find the ID. For `appinsights` it is the **Application ID** under **API Access** of the resource. For `loganalytics` it is
   the **Workspace ID** on the overview of the workspace.
2. Give the person or identity that runs the command a role that can read this one resource. Microsoft's examples use
   **Reader** for [Application Insights](https://learn.microsoft.com/en-us/azure/azure-monitor/app/azure-ad-authentication) and
   [Log Analytics](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/api/access-api). Assign it at the resource, not at the subscription.
3. Sign in. The command tries only these, in this order, and never opens a browser:
   - a service principal in `AZURE_TENANT_ID`, `AZURE_CLIENT_ID` and `AZURE_CLIENT_SECRET` or `AZURE_CLIENT_CERTIFICATE_PATH`
   - a workload identity, for example in a pipeline or in Kubernetes
   - a managed identity
   - the account of the Azure CLI after `az login`

`AZURE_TOKEN_CREDENTIALS` can shorten this list. `prod` leaves out the Azure CLI. `dev` uses only the Azure CLI, so it ignores a
service principal. `EnvironmentCredential`, `WorkloadIdentityCredential`, `ManagedIdentityCredential` or `AzureCliCredential` uses only that
one. With any other value, such as `InteractiveBrowserCredential`, the command stops, because
[Azure.Identity](https://learn.microsoft.com/en-us/dotnet/azure/sdk/authentication/credential-chains) would use that sign-in.

```sh
az login
super trace failure --job-key <job key> --backend appinsights --source <application ID> --project ./InvoiceRobot
```

**API keys are rejected.** Microsoft [retires them for queries](https://azure.microsoft.com/updates/transition-to-azure-ad-to-query-data-from-azure-monitor-application-insights-by-31-march-2026).
The command stops if it finds `--api-key`, `SUPER_TRACE_API_KEY`, a connection string or `SUPER_TRACE_AUTHORIZATION`
with one of these two backends.

The command sends one query for one job. It reads at most 20,000 records, faults and failed activities first, then the longest.
Argument values of successful activities stay in Azure. The service has [its own limits](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/service-limits)
for size and rate. Only the public Azure cloud is supported.

`appinsights` asks for a token for `https://api.applicationinsights.io` and `loganalytics` for one for `https://api.loganalytics.io`.
Queries of `loganalytics` go to the newer address `https://api.loganalytics.azure.com`. Microsoft's
[client library](https://github.com/Azure/azure-sdk-for-net/blob/47cac971b6bf14067622b121ded77a59edafee08/sdk/monitor/Azure.Monitor.Query.Logs/src/Models/LogsQueryAudience.cs) uses the same audience for tokens.

### Grafana Tempo and Jaeger

Use an `https` address. Only a server on the same computer can use `http`. If the server needs a sign-in, set
`SUPER_TRACE_AUTHORIZATION` to the full value of the `Authorization` header, such as `Bearer <token>`. Use a token that can
only read. The command sends it to the scheme, host and port of `--source` and nowhere else. For a Tempo server with
[tenants](https://grafana.com/docs/tempo/latest/operations/manage-advanced-systems/multitenancy/) add `--tenant`.

The trace ID of a job is normally its key without hyphens, so the command asks for this trace first. A workflow run that
[continues the trace of its caller](trace-context.md) has another ID, and one job can have runs of both kinds. So the command always
searches for the attribute `io.github.marius_bughiu.super.job.key` too, in the last seven days. Change this with `--lookback`. If the
first trace is older, the search covers the same number of days around it.

If this search fails or misses the first trace, the result is not complete. A note says so. The exit code is then 3 for a job
without a failure, because another run can have failed.

**This search needs Jaeger 2.19 or later.** Older versions have [other parameter names](https://github.com/jaegertracing/jaeger/blob/v2.18.0/cmd/jaeger/internal/extension/jaegerquery/internal/apiv3/http_gateway.go)
and no search by attribute. Some storages of Jaeger search only within one service. Pass the process name with `--service` for these. Older versions still show a trace
that has the ID of the job.

The command uses the documented [Tempo](https://grafana.com/docs/tempo/latest/api_docs/) paths `/api/v2/traces` and `/api/search`
and the [Jaeger](https://www.jaegertracing.io/docs/latest/architecture/apis/) path `/api/v3/traces`. The older `/api/traces` of
Jaeger is an internal API, so it is not used.

### Failure snapshots

Copy the snapshots of the job to a folder or point `--source` at the folder of the Robot. Read access is enough. The command reads
`*.json` in this folder, not in subfolders, and ignores other files. A snapshot holds the last activities before the fault
and not how they are nested.

A published process can lack the IdRef, because [compilation can remove it](failure-snapshot.md#read-the-report-and-set-a-breakpoint). The location is then only
`matched` by name and type, or `unknown`. Whether a Robot keeps the IdRef is [not verified](robot-compatibility.md#job-traces).

A snapshot describes one workflow run, not the job. If another workflow started this run, it can have handled the failure. The output says so.
Compare with the state of the job in Orchestrator.

Reading from a storage bucket is not supported yet. Download the files first. The [Orchestrator client](orchestrator.md#read-a-text-asset-or-a-bucket-file)
can read a bucket file whose path you know, but it cannot list a bucket to find the snapshots of a job.

## How certain are the file and the IdRef

A breakpoint at the wrong activity costs more time than none. So each location says what it is based on.

| `basis` | Meaning |
| --- | --- |
| `confirmed` | The run recorded the IdRef, and exactly one activity in the project has this IdRef, name and type, with the same CLR namespace. |
| `recorded` | The run recorded the IdRef. The file is the one that the run started with. The activity can be in a file that it invokes. `candidates` lists an activity whose namespace cannot be compared. |
| `matched` | The run recorded no IdRef. Exactly one activity in the project has this name and type. **This is no proof.** |
| `unknown` | Several activities fit, or none does. Up to five are listed under `candidates`. |

Pass the project in the version that the job ran. Compare it with the version in the first line of the output. Telemetry cannot
prove a location, because it has the [definition ID](telemetry/1.2.0.md) of the runtime and not the IdRef. The runtime assigns that number when it loads a workflow, so the
XAML file does not contain it. If a workflow in the project cannot be read, nothing is confirmed.

An activity in XAML can have a web address instead of its CLR namespace. The addresses of the workflow framework and of UiPath each stand for
several known namespaces. Any other address does not tell the namespace, so such an activity is never `confirmed`.

## Continue in the debugger

`breakpoint` appears if one activity fits. It is the value for `--breakpoints` of
[`uip rpa debug`](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-rpa-run-debug), which needs Windows.
Put it in single quotes. An IdRef can contain a backtick.

```powershell
uip rpa debug start --project-dir ./InvoiceRobot --file-path Main.xaml --breakpoints 'workflowFile=Workflows/Post.xaml,activityIdRef=Throw_1'
```

[`--project-dir`](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-rpa) is the project folder in the version that the job ran. Without
it the command uses the current folder. `--file-path` is the workflow to start and `workflowFile` is the one with the activity, both relative to the project
folder. Check the location first if its basis is `matched`. Debugging runs the workflow for real, so use test data and test systems.
This hand-off is [not verified](robot-compatibility.md#job-traces).

## Output

`--json` writes one object. The MCP tools return the same one.

| Field | Content |
| --- | --- |
| `notice`, `schemaVersion`, `view`, `jobKey`, `backend` | What this is. A new minor version only adds fields. |
| `complete` | `false` if the store has or can have more records of the job |
| `job` | `process`, `version`, `outcome`, `failed` if the outcome is known, `start`, `durationMs`, `activitiesFound` and the [counts of the run](run-summary.md) if it recorded them |
| `faults[]` | `exception`, `message`, `time`, `handled`, `kind`, `activity`, `activityType`, `location`, `breakpoint`, `path`, `causes` and `values`. Those that nobody handled come first. An activity that failed without a recorded exception is listed without `exception`. |
| `activities[]` | `name`, `type`, `state`, `start`, `durationMs`, `ownMs`, `parent` and `location`. `ownMs` leaves out the time of recorded activities inside. |
| `groups[]` | Only if `get` leaves activities out: `name`, `type`, `count`, `failed`, `totalMs` and `longestMs` of the 20 names with the most time |
| `omitted` | How many `activities` and `faults` are left out |
| `notes` | What is missing and why. The text output shows them too. |

Empty values are left out. The JSON stays below `--max-output`, 40,000 bytes unless you change it. For a longer job, `get` keeps the failed and the
longest activities, adds `groups` and counts the rest in `omitted`. At most 20 faults with 32 values each are shown. If that is still too long, the faults lose their
path, causes, values and candidates, and then file names and IdRefs above 60 characters. A note names everything that is left out.

`--json` writes characters outside ASCII as `\u` escapes, so the encoding of the console cannot change them. The text output uses that
encoding, which may not have every character. Use `--json` in scripts.

The `outcome` is that of the workflow run in which the job started. It is `Unfinished` if the last recorded part of the job has no end: the job is paused or
running, or records are lost. It is `Unknown` if the record of the job is missing, or if several runs
[without a known caller](telemetry/1.2.0.md#count-jobs) ended differently, because a caller can handle a failure. Runs also differ if only one of them has
the status Error, which [Record Exception](custom-spans.md#record-exception) can set on a run that ends normally.

| Exit code | Meaning |
| --- | --- |
| 0 | Found, and no failure of the job |
| 1 | The job failed. With `snapshots`, a workflow run of the job failed. |
| 2 | Invalid input, no access or no connection |
| 3 | Nothing found, the outcome is `Unfinished` or `Unknown`, or only a part of the records could be read |

A run removes secrets [before it sends them](redaction-policy.md). The command filters all text once more, because the rules of a run can have been weaker.
It replaces values of names such as `password`, `token` or `key`, also in JSON inside a message or a name, and [known kinds of secrets](redaction-policy.md) in any text. Control characters
become `?`. A secret in an unusual form under a harmless name can still get through. Handle the output like the telemetry itself.

## Use it from a coding agent

`super mcp` is a [Model Context Protocol](https://modelcontextprotocol.io/specification/2026-07-28) server on standard input and output. No tool is on by
default. `--tools trace` turns on the group `trace`, the only one so far. To call MCP servers from a workflow, use the
[MCP activities](mcp.md) instead.

For Claude Code, put this in [`.mcp.json`](https://code.claude.com/docs/en/mcp) in the project:

```json
{
  "mcpServers": {
    "super": {
      "command": "super",
      "args": ["mcp", "--tools", "trace", "--backend", "appinsights", "--source", "<application ID>", "--project", "."]
    }
  }
}
```

For Codex, put this in [`~/.codex/config.toml`](https://developers.openai.com/codex/mcp/). `env_vars` names the variables that Codex passes on, so no secret is in the file:

```toml
[mcp_servers.super]
command = "super"
args = ["mcp", "--tools", "trace", "--backend", "tempo", "--source", "https://tempo.example.com", "--project", "."]
env_vars = ["SUPER_TRACE_AUTHORIZATION"]
```

Then ask, for example, "Why did job 813bc423-dc95-4196-9094-f0dca4d57a4e fail?"

- **You choose the source.** A tool takes a job key, and `slowest_activities` also takes a count. The model cannot name another server, folder, project or credential.
- **The tools only read.** They carry `readOnlyHint`. This is information for the client and not a protection. A [test](../tests/Super.Cli.Tests/Mcp/McpServerTests.cs)
  fails if a tool lacks it or if its code could write a file, start a process or change a server. Sign-in through the Azure CLI starts `az` inside Microsoft's library.
- **`super guard` does not see these calls.** [It checks](agent-guard.md#limits) `uip` commands in the shell tools of an agent, and `super mcp` is another program.
  The limits are the source that you choose and the role of the identity.
- **Results are data.** An exception message or a display name can contain text from an email or a web page, and that text can be written as an instruction to the model. The server says in
  its instructions and in `notice` that results are data. No model follows this reliably. Keep the approval of the client on for tools that change something or send data elsewhere.
- **The model provider receives the results.** Check that this is allowed for the data of your jobs. Limit the identity to the resources that the agent may see.
- Each result holds the report twice, as structured content and as text, as the protocol recommends. `--max-output` limits one copy. Clients have their own limits.
- `failed` in a result describes the job. An error of the tool itself is marked with `isError`.

## Overlap with uip traces

[`uip traces spans get --job-key`](https://docs.uipath.com/uipath-cli/standalone/latest/user-guide/uip-traces) reads LLM Observability spans of a job from UiPath.
Its page does not say whether it also returns the activity traces of Robot 2026.10, and this is [not verified](robot-compatibility.md#job-traces).

| | `uip traces` | `super trace` |
| --- | --- | --- |
| Source | UiPath Automation Cloud | Your Azure resource, Tempo, Jaeger or snapshot folder |
| Documented content | Spans of agents and LLM calls | Activities, faults and results of a run with Super |
| Location in the project | Not documented | File and IdRef with their basis |

Use `uip traces` for agents. Use both if an agent calls an automation. A run with Super can [share the trace ID](trace-context.md) of its caller.

## Why these libraries

- **MCP:** the official [ModelContextProtocol.Core](https://www.nuget.org/packages/ModelContextProtocol.Core/2.5.0) 2.5.0 (Apache-2.0) adds five DLLs and 2.4 MB.
  Clients in use speak protocol versions with a different way to start: the one from 2026-07-28 has no `initialize` any more. The library supports both. An own server would have to follow each
  version. The full `ModelContextProtocol` package adds hosting that this tool does not need.
- **Sign-in:** [Azure.Identity](https://www.nuget.org/packages/Azure.Identity/1.21.0) 1.21.0 (MIT) adds 17 DLLs and 2.9 MB. `M.Super.AppInsights.Activities` uses it too. A token in a variable would need no library,
  but it expires after about an hour, which stops a running MCP server, and it would sit in configuration files.

A new tool group is one entry in [ToolGroup.cs](../src/Super.Cli/Mcp/ToolGroup.cs). Create its tools with `ToolGroup.Tool`, which marks them as read-only.

## What is verified

Tests run every backend against [synthetic answers](../tests/Super.Cli.Tests/Trace) in the documented format, a 10,000-activity job, and the server with the official MCP client and three
protocol versions. Microsoft's [KQL parser](https://github.com/microsoft/Kusto-Query-Language) accepted both queries on 2026-12-24 with the documented columns. No query ran on
a workspace with data, a real Tempo or Jaeger server, or a real coding agent. The [open checks](robot-compatibility.md#job-traces) list this.
