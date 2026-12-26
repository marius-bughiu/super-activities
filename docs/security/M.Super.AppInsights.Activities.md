# M.Super.AppInsights.Activities

This package sends each job to Application Insights as [one transaction](../app-insights-transactions.md): a request for the job,
a dependency for each activity and an exception for each fault. **Track Event** adds events. It sends nothing until
someone sets a connection string. On this page, "events" means all of them unless a table says otherwise.

This page was checked against `Azure.Monitor.OpenTelemetry.Exporter` 1.10.0, `Azure.Identity` 1.21.0,
`Azure.Core` 1.63.0 and `Microsoft.Identity.Client` 4.90.0. Super passes events to these Microsoft
libraries, so an upgrade can change the destinations and the added data.

## Destinations

Connections use HTTPS on port 443 unless the table shows `http://`.

| Destination | When | What is sent |
| --- | --- | --- |
| The `IngestionEndpoint` of the connection string, followed by `/v2.1/track`. For example `https://southcentralus.in.applicationinsights.azure.com/v2.1/track` | A batch of events is ready, or [stored events](#local-files) from an earlier run are due | [Events](#data) |
| `https://dc.<suffix>/v2.1/track` or `https://<location>.dc.<suffix>/v2.1/track` | The connection string has an `EndpointSuffix` and no `IngestionEndpoint` | Events |
| `https://dc.services.visualstudio.com/v2.1/track` | **The setting holds only an instrumentation key**, or a connection string without an endpoint. Super logs a warning. | Events |
| Another host in the same Azure domain, such as a second host under `applicationinsights.azure.com` | Azure answers with a redirect. [A test](../../tests/Super.AppInsights.Activities.Tests/AzureMonitorEventSinkTests.cs) checks that a redirect to another domain or to `http://` is refused. | Events |
| The same ingestion address | A workflow runs [Check Super Connections](../outbound-http.md#check-the-connection-on-demand) | A HEAD request without events or a token |
| `login.microsoftonline.com`, `login.microsoftonline.us` for US Government, or both `login.chinacloudapi.cn` and `login.partner.microsoftonline.cn` for China | **Authentication** is `ServicePrincipal` | Tenant ID, client ID and client secret |
| `http://169.254.169.254/metadata/identity/oauth2/token`, or the address that the Azure host puts in `IDENTITY_ENDPOINT` or `MSI_ENDPOINT`. With the Azure Arc agent, `http://127.0.0.1:40342/metadata/identity/oauth2/token` | **Authentication** is `ManagedIdentity` | The client ID of the identity, if one is set. Some Azure hosts also expect a key, which they put in `IDENTITY_HEADER` or `MSI_SECRET`. |
| `login.microsoftonline.com`, or the host in `AZURE_AUTHORITY_HOST` | **Authentication** is `ManagedIdentity` and the executor has `AZURE_FEDERATED_TOKEN_FILE`, `AZURE_TENANT_ID` and a client ID, as with [workload identity on AKS](https://learn.microsoft.com/en-us/azure/aks/workload-identity-overview). This replaces the request in the row above. | Tenant ID, client ID and the token in the file. If the host is not a known Microsoft host, `login.microsoftonline.com` also gets a request with its name and the tenant ID. |

With `ConnectionString` authentication you can send events to a collector of your own. Super then
accepts any host and port, and also `http://`, which sends the events unencrypted. The other two modes
accept only Azure's own hosts over HTTPS.

By default these requests go through the [proxy of the machine](M.Super.Extensions.Core.md#proxy). A proxy can read
everything that you send to an `http://` collector.

### Traffic that the Azure SDK adds

The SDK also reports on itself to Microsoft. These requests ignore Super's
[proxy, certificate and TLS settings](../outbound-http.md). They use the proxy of the machine even if you
set `proxyMode` to `none`.

| Destination | When | What is sent |
| --- | --- | --- |
| `https://westeurope-5.in.applicationinsights.azure.com/v2.1/track` for 12 European regions, or `https://westus-0.in.applicationinsights.azure.com/v2.1/track` for the other regions that the SDK knows, including three in China | One minute after a sender starts, then every 15 minutes, and when a sender closes | [Usage statistics](https://learn.microsoft.com/en-us/azure/azure-monitor/app/application-insights-faq), called Statsbeat. They contain your instrumentation key, the machine and process names, the operating system, the .NET and SDK versions, the kind of Azure host, the short name of the ingestion host, and counts and durations of requests with status codes and exception types. On an Azure VM they also contain its VM ID and subscription ID. On App Service, Functions or AKS they contain the name of the site or the ID of the cluster. |
| `http://169.254.169.254/metadata/instance/compute` | Before the first statistics, and after the first attempt to deliver events. An HTTP error does not count while **Allow offline storage** is off. | Nothing about the workflow. The SDK asks whether the machine is an Azure VM. |

The statistics contain no event names, activity names, properties or arguments. The SDK sends no
statistics if the ingestion host does not start with a region that it knows. That is the case for a bare
instrumentation key, for your own collector and for some newer regions. The metadata request after a
delivery attempt happens with every host.

To stop both requests, set these variables for the executor before it starts:

```text
APPLICATIONINSIGHTS_STATSBEAT_DISABLED=true
APPLICATIONINSIGHTS_SDKSTATS_DISABLED=true
```

You need both. The first one stops the statistics but not the metadata request after a delivery attempt.
The second one stops only that request. Live metrics, performance counters and the SDK's own
request metrics are always off. One small metric goes to your own resource, as described [below](#what-the-sdk-adds).

On 2026-12-23 Super's sender ran on macOS with .NET 8 behind a local proxy that recorded each request
and let nothing out. The proxy refused HTTPS connections, which showed the hosts on this page, except for
managed identity and redirects. It answered for a test collector with success and with errors, which showed
when the metadata request follows a delivery attempt. The effect of both variables was recorded too. The hosts for
managed identity were recorded in a test client without a network. The timing and the list of regions come from the
[SDK source](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/Statsbeat/StatsbeatConstants.cs).
A capture on a Robot with a live resource [is still open](../robot-compatibility.md#verify-the-security-review-pack).

## Data

### Job, activities and faults

| Item | Fields |
| --- | --- |
| Request | Process name or root activity in `name`, the outcome in `responseCode`, `success`, start and `duration` |
| Dependency | Display name of the activity in `name`, or `process` and the queue name for a [queue item](#queue-items). Its state in `resultCode`, `success`, start and `duration` |
| Exception | Class name of the exception and a message. **Its text leaves only with Capture exception messages**, which is off by default. Super never sends a stack trace, so `hasFullStack` is false. |

Each item also has these tags:

| Tag | Content |
| --- | --- |
| `ai.cloud.role` | Process name |
| `ai.cloud.roleInstance` | **Machine name** |
| `ai.application.ver` | Version of the process package |
| `ai.operation.id`, `ai.operation.parentId`, `ai.operation.name` | Trace ID, parent and process name |
| `ai.internal.sdkVersion` | Versions of .NET, OpenTelemetry and the exporter |

If `APPLICATIONINSIGHTS_CLOUD_ROLE_NAME`, `APPLICATIONINSIGHTS_CLOUD_ROLE_INSTANCE` or `APPLICATIONINSIGHTS_COMPONENT_VERSION`
is set for the executor, its value replaces the role, the machine name or the version. To withhold a name, add a
pattern for it to the [redaction policy](../redaction-policy.md).

The dimensions below start with `io.github.marius_bughiu.super.`, except `error.type`, `_MS.links` and the names that start with
`messaging.`. The [telemetry conventions](../telemetry/1.2.0.md) describe each field.

| Item | Dimensions |
| --- | --- |
| All three | `schema.version`, `job.key`, and `error.type` after a failure. With a [signed policy](../signed-policy.md) also `policy.id`, `policy.version` and `policy.sha256`. |
| Request | `run.outcome`, `run.segment`, `run.suspended`, `workflow.file`, `workflow.instance.id`, `process.key`, and the counts of the [run summary](M.Super.Diagnostics.Activities.md#data) and the totals of the [AI usage](../ai-usage.md) if these packages are installed. `folder.name`, `robot.name`, `tenant.name` and `organization.id` only if you enter them on Super Initialize. |
| Dependency | `activity.type`, `activity.clr_type`, `activity.id`, `activity.instance.id`, `activity.state`, `activity.started` for a step that never ran, `activity.milestone`, and the attributes of your [custom spans](../custom-spans.md) |
| Exception | The dimensions of its dependency, `activity.display_name`, `workflow.file`, `fault.kind` and `fault.handled` |
| Dependency and exception | **Argument values** as `activity.argument.<name>`, only with **Capture arguments**. It is off by default. |
| Request and dependency | `_MS.links` with the trace and span IDs of linked jobs. See [queue items](#queue-items). |

#### Queue items

**Link Trace From Item** adds fields to the container around it. **They leave the Robot also without Capture arguments.** The
dependency of the container and its exceptions have

- `queue.name`, if the author entered a **Queue name**. The name of the dependency then has it too.
- `messaging.message.id`, if the author entered an **Item ID** and the container handled one item
- `messaging.system.name`, `messaging.operation.name` and `messaging.operation.type`, which always have the same values
- `_MS.links` with the trace ID and span ID of the job that added each item. The request has this link instead if no container is sent.

The queue name and the item ID pass the redaction rules, which can miss personal data. Do not use a reference with personal
data as the item ID. The request of a [suspended job](../app-insights-transactions.md#jobs-that-pause) also links to the part before it, and a
request can link to the [caller](../trace-context.md).

### Events

**Track Event** sends one event. With **Legacy events** on, each activity also sends one, as in version 1. It is off by default.
Versioned names start with `io.github.marius_bughiu.super.` and replace the default names when
**Use versioned dimensions** is on.

| Content | Default name | Versioned name | Sent with |
| --- | --- | --- | --- |
| Event name | `Activity`, or the project's **Event name**. Track Event uses its own. | The same | Every event |
| Time | `timestamp` | The same | Every event |
| Display name of the activity | `ActivityName` | `activity.display_name` | Legacy events |
| Position in the workflow | `ActivityId` | `activity.id` | Legacy events |
| Class name | `ActivityType` | `activity.clr_type`, `activity.type` | Legacy events |
| ID of this execution | `ActivityInstanceId` | `activity.instance.id` | Legacy events |
| Final state | `State` | `activity.state` | Legacy events |
| Duration, if known | `DurationMs` | `activity.duration_ms` | Legacy events |
| Milestone from an [activity rule](../activity-rules.md) | `Milestone` | `activity.milestone` | Legacy events |
| **Argument values** | `Arg.<name>` | `activity.argument.<name>` | Legacy events, only with **Capture arguments** on |
| Properties that the author adds | Their own names. Some reserved names get the prefix `super.property.` or `io.github.marius_bughiu.super.property.`. | `property.<name>` | Track Event |
| Workflow instance | `WorkflowInstanceId` | `workflow.instance.id` | Both |
| Trace ID | `OperationId`, on Track Event only | `trace.id` | Runs with Super Initialize |
| Job ID | Not sent | `job.key` | Jobs that report an ID |
| Version of the conventions | Not sent | `schema.version` | Every event |

**Add Span Event** sends one event with its name, time and attributes, and with `schema.version` and `job.key`. With a
[signed policy](../signed-policy.md) every event also has `policy.id`, `policy.version` and `policy.sha256`, always with the prefix.
Custom code can also send an event directly. It has only the name, the time, the properties, the version and the tags.

Names and values pass the [redaction rules](../telemetry-capture.md) before they enter the queue. The
rules mask what they recognize and can miss personal data in free text, such as an activity name. A long value is
[shortened](../app-insights-transactions.md#long-names-and-values) and gets a second dimension with its length.

### Records from other packages

Other Super packages can hand a record to this one. The event name is the type below after
`io.github.marius_bughiu.super.`. The event has the content as JSON text in `Record`, with
`workflow.instance.id`, `trace.id` and, if known, `job.key`. Provenance adds `job.provenance.id`.

| Type | When | Content |
| --- | --- | --- |
| `job.provenance`, `job.provenance.assembly`, `job.provenance.drift` | The project depends on [M.Super.Audit.Activities](M.Super.Audit.Activities.md#data) | Machine, process, package and DLL versions and hashes |
| `job.summary` | The project has [M.Super.Diagnostics.Activities](M.Super.Diagnostics.Activities.md#data). On by default. | Counts of a run, slowest activities and exception types |
| `ai.call`, `ai.usage`, `ai.budget` | A step writes an [AI record](../ai-audit-records.md) or a [budget](../ai-usage.md) is set | Model, tokens, cost and outcome. Texts only with **AI text previews**. |
| `policy.unavailable`, `policy.rejected`, `policy.gap` | The operator uses a [signed policy](../signed-policy.md) | ID and version of the policy and the reason |
| `ai.guardrail` | A [Guardrails activity](M.Super.Guardrails.Activities.md#data) runs | Verdict, score, rule names, text lengths and SHA-256 hashes. Never the text. |
| `diagnostics.flight` | The [flight recorder](M.Super.Diagnostics.Activities.md#data) has the target `Sinks` | The last steps of the workflow, with arguments if the recorder captures them |
| `security.event` | The operator sets `SUPER_SIEM_REGISTERED_SINKS=true` | The [security event](M.Super.Siem.Activities.md#data), including machine and user names |

### What the SDK adds

- Your instrumentation key in `iKey`. [`TheEnvelopesHoldOnlyTheFieldsOnTheSecurityPage`](../../tests/Super.AppInsights.Activities.Tests/TransactionTests.cs)
  fails if an upgrade adds a field or a tag.
- One metric `_OTELRESOURCE_` with each batch of requests and dependencies. It repeats the role, the machine name and the version. Set
  `OTEL_DOTNET_AZURE_MONITOR_ENABLE_RESOURCE_METRICS=false` for the executor to stop it.
- A `User-Agent` header with the .NET version and the full name of the operating system, and a
  random request ID.

Azure also sees the public IP address of the connection. Microsoft describes
[how it uses and masks the address](https://learn.microsoft.com/en-us/azure/azure-monitor/app/ip-collection).

## Local files

None by default. **Allow offline storage** keeps unsent events on disk in readable form. See
[Application Insights offline events](local-artifacts.md#application-insights-offline-events). The OpenTelemetry library
writes [its own log](local-artifacts.md#opentelemetry-diagnostics-log) if someone adds a file `OTEL_DIAGNOSTICS.json`.

## Secrets

- **Client secret** for `ServicePrincipal`. Supply it in `SUPER_APPINSIGHTS_CLIENT_SECRET`, through
  **Credentials** on Super Initialize or as an asset. Super ignores a value written in Studio, in the
  machine file or in the plain **Configuration** input.
- **Connection string.** Treat it as sensitive. Without Entra authentication anyone who has it can
  send events to your resource. It cannot read them. Set it in `SUPER_APPINSIGHTS_CONNECTION_STRING`
  or `APPLICATIONINSIGHTS_CONNECTION_STRING`, or as an asset.
- **Keys of the Azure host** for managed identity, in the variables `IDENTITY_HEADER` and `MSI_SECRET` or in the file
  that `AZURE_FEDERATED_TOKEN_FILE` names. The host supplies them and the SDK reads them.
- **Proxy password**, as described for [M.Super.Extensions.Core](M.Super.Extensions.Core.md#secrets).

Super writes none of them to the log. Error messages name the setting and leave out its value.

The SDK also reads variables that can move its requests to another address. Whoever controls the
environment of the executor controls these destinations:

- `APPLICATIONINSIGHTS_STATS_CONNECTION_STRING` for the usage statistics
- `IDENTITY_ENDPOINT`, `MSI_ENDPOINT` and `AZURE_POD_IDENTITY_AUTHORITY_HOST` for managed identity
- `AZURE_FEDERATED_TOKEN_FILE` and `AZURE_AUTHORITY_HOST` for workload identity. The host in the second one gets the
  token in the file, so set it only to a host of Microsoft Entra ID.
- `AZURE_REGIONAL_AUTHORITY_NAME` and `MSAL_FORCE_REGION` for a service principal and for workload identity, only to a
  host under `login.microsoft.com`

The client secret of a service principal goes only to Microsoft's sign-in hosts, also with these variables.
[`OnlyTheTokenOfAManagedIdentityCanLeaveMicrosoftsHosts`](../../tests/Super.AppInsights.Activities.Tests/IdentityTests.cs)
checks both cases.

## Permissions

- On the Robot, the account that runs the job. No administrator rights.
- In Azure, nothing for `ConnectionString`. The other modes need the role **Monitoring Metrics
  Publisher** on the Application Insights resource and nothing else.
- To deploy the optional [workbook and alert rules](../app-insights-workbook.md), permission to change the resource group of the
  workspace, for example **Contributor**. With `senderObjectIds` the template also assigns the role above, which needs **Owner** or a
  similar role. The Robot needs neither. An alert rule reads the workspace with the permissions of the person who deployed it, and
  sends the name of a process to the receivers that you choose.
- In Orchestrator, only access to the assets that you refer to in settings.

## Cryptography

TLS for each connection, and SHA-256 for the name of the offline folder. The
[inventory](cryptography.md#outside-the-table) also lists what the Microsoft libraries can use.

## When it fails

It fails open. The job continues and events can be lost.

- An invalid connection string, identity or [network setting](../outbound-http.md) stops the sender for
  the run with one log line. Super never tries another destination or a weaker sign-in.
- A full queue drops new events. Rejected batches are not repeated by Super. The
  [run summary](../diagnostics.md#reading-the-log) counts both.
- The end of the run waits for delivery up to **Flush timeout**, five seconds by default and 30 at most.

To turn it off, set `SUPER_DISABLED_EXTENSIONS=Super.AppInsights.Activities.AppInsightsActivityExtension`
for the executor. No project or workflow can turn it on again. `OTEL_SDK_DISABLED=true` has the same effect. The project setting **Enabled** also
stops all sending, including events left over from an earlier run.
