# Send security events to Microsoft Sentinel

The [Security Event Forwarder](security-events.md) in `M.Super.Siem.Activities` can send its records
straight to a table in Microsoft Sentinel, through the
[Logs Ingestion API](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/logs-ingestion-api-overview) of Azure Monitor.
Use it on Robots without Azure Monitor Agent. If the agent already runs on the machine, let it collect the
[Windows event log](event-log.md) instead. The log and the [files](security-events.md#read-the-files) outlast a longer
outage of Azure.

No event has been sent to a real workspace yet, and nobody has deployed the template. The automated tests use a
[model of the API and of the sign-in](../tests/Super.Siem.Activities.Tests/AzureServer.cs) that follows Microsoft's
documentation. The open checks are [listed here](robot-compatibility.md#verify-the-microsoft-sentinel-destination).

## Set it up

You need a resource group, and permission in it to create resources and role assignments, for example **Owner**.

1. Decide who sends. On an Azure VM, in App Service or on a server with Azure Arc use a
   [managed identity](#the-identity). Otherwise register an application in Microsoft Entra ID.
   Note the **object ID** of the identity, or of the service principal of the application. Its **Enterprise applications**
   page shows it. The object ID on the page of the app registration is a different one.
2. Unpack the NuGet package. `tools/sentinel` holds the [template](../src/Super.Siem.Activities/tools/sentinel/main.bicep),
   its list of columns and the query functions. Use the template of the package version that your processes use.
3. Deploy it from that folder into the resource group of your workspace:

   ```shell
   az deployment group create --resource-group rg-security --template-file main.bicep --parameters workspaceName=log-security "senderObjectIds=['00000000-0000-0000-0000-000000000000']" --query properties.outputs
   ```

   For an empty resource group add `createWorkspace=true`. The template then creates the workspace and turns on Microsoft
   Sentinel. Do not add it for a workspace that exists, because the template would reset its settings.
   Add `retentionInDays=<days>` and `totalRetentionInDays=<days>` to keep the events for another time than the default of the
   workspace. [Updates](#update-the-template) need the same values.
   The rule must be in the region of the workspace. Add `location=<region>` if the resource group is in another one.
4. Turn on the forwarder as in the [first steps](security-events.md#turn-it-on-in-a-test-deployment).
   You can leave out the folder. We recommend keeping it, because the files survive an outage of Azure.
5. Set these variables in the environment of the Robot and restart it. The first two are outputs of the deployment.
   A managed identity needs no more than them:

   ```text
   SUPER_SIEM_SENTINEL_ENDPOINT=https://super-security-events-abcd.westeurope-1.ingest.monitor.azure.com
   SUPER_SIEM_SENTINEL_RULE_ID=dcr-00000000000000000000000000000000
   ```

   An application with a secret also needs these:

   ```text
   SUPER_SIEM_SENTINEL_TENANT_ID=00000000-0000-0000-0000-000000000000
   SUPER_SIEM_SENTINEL_CLIENT_ID=00000000-0000-0000-0000-000000000000
   SUPER_SIEM_SENTINEL_CLIENT_SECRET=asset:SentinelSecret
   ```

6. Run a workflow with **Check Super Connections** and **Test Security Sink** after **Super Initialize**.
   The first one reports the network route to `SecuritySentinel`. It does not sign in, so it cannot tell whether Azure
   accepts the events. **Delivered** of the second one can. A new role assignment can need
   [30 minutes](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/tutorial-logs-ingestion-code#troubleshooting).
7. Search for the test event. The first events of a new table can take 15 minutes to appear.

   ```kusto
   SuperSecurity(starttime=ago(1h)) | where EventName == "test"
   ```

[All settings](security-events.md#settings) are in one table. The [network profile](outbound-http.md)
of Super applies, with its proxy, certificate authorities, client certificate and timeout.
Certificates are always checked. Azure Monitor accepts only
[TLS 1.2 and later](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-security). Super offers what the
operating system allows. Set `minimumTls` in the network profile to refuse older versions on the Robot too.

### What the template creates

| Resource | Purpose |
| --- | --- |
| Table `SuperSecurity_CL` | One typed [column](#columns) for each field |
| Data collection rule `super-security-events` | Receives the events at an endpoint of its own, sets `TimeGenerated` and writes them to the table |
| Role **Monitoring Metrics Publisher**, on this rule only | Lets each identity in `senderObjectIds` send events. It cannot read them. |
| Functions `SuperSecurity` and the [ASIM parsers](#asim-parsers) | Queries without duplicates and in the normalized schema of Sentinel |
| Data collection endpoint, only with `privateLink=true` | Entrance for a [private link](#private-link) |

### Update the template

Deploy the template of the new package version again after each update of the package. It adds the new columns. Update the table
before the Robots, because Azure drops a field without a column [and does not tell the sender](#fields-and-events-that-azure-drops).

A deployment also sets everything else in the template again. Use the parameters of the first deployment, with these exceptions:

- **Leave out `createWorkspace=true`.** The workspace exists now, and the template would reset its settings.
- **Repeat the retention.** Without `retentionInDays` and `totalRetentionInDays` the table goes back to the
  [default of the workspace](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-retention-configure#configure-table-level-retention),
  also if you changed the retention in the portal. Azure
  [removes older events 30 days later](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-retention-configure#how-retention-modifications-work).
  Until then you can set the old values again.
- **Add your own changes again.** The deployment replaces the transformation of the rule and the functions, so a filter that you
  added to the rule is gone.

This command shows both values of the table:

```shell
az monitor log-analytics workspace table show --resource-group rg-security --workspace-name log-security --name SuperSecurity_CL
```

### The address

Use the **logs ingestion** endpoint of the data collection rule or of a data collection endpoint, without a path. The address gets
a token, so Super sends it only to these hosts, over HTTPS and port 443:

| Cloud | Host | Sign-in |
| --- | --- | --- |
| Azure | `*.ingest.monitor.azure.com` | `login.microsoftonline.com` |
| Azure Government | `*.ingest.monitor.azure.us` | `login.microsoftonline.us` |
| Azure operated by 21Vianet | `*.ingest.monitor.azure.cn` | `login.partner.microsoftonline.cn` |

The host also selects the sign-in service and the scope of the token. There is no setting for the cloud. Any other host turns
the destination off for the run, also one that forwards to Azure.
Let the firewall pass both hosts. A managed identity needs only the first one.

### The identity

Super uses the managed identity of the machine unless you name an application with `SUPER_SIEM_SENTINEL_TENANT_ID` and
`SUPER_SIEM_SENTINEL_CLIENT_ID`. An application needs exactly one of the credentials in this table.

| Sign-in | Settings |
| --- | --- |
| Managed identity of an Azure VM, App Service or Functions | None. `SUPER_SIEM_SENTINEL_CLIENT_ID` selects one of several user-assigned identities. |
| Managed identity of a server with Azure Arc | None. The user of the Robot must be a member of the local group **Hybrid Agent Extension Applications** on Windows or `himds` on Linux. Restart the Robot after you install the agent. |
| Workload identity federation | `SUPER_SIEM_SENTINEL_TOKEN_FILE`, the path of a file with the token of the other identity provider. Super reads it again for each sign-in. |
| Certificate | `SUPER_SIEM_SENTINEL_CERTIFICATE_THUMBPRINT` for the Windows store of the user, or of the machine with `SUPER_SIEM_SENTINEL_MACHINE_STORE`. Elsewhere `SUPER_SIEM_SENTINEL_CERTIFICATE_PATH` for a PFX file and `SUPER_SIEM_SENTINEL_CERTIFICATE_PASSWORD`. |
| Secret | `SUPER_SIEM_SENTINEL_CLIENT_SECRET` |

Prefer a managed identity, because then no secret exists. Every process on such a machine can use the identity, so give it no other
roles.

The client secret and the password of the certificate are secrets. They have two places:

- The environment variable, with the value itself or with `asset:Name`.
- The [machine file](machine-configuration.md), with `asset:Name` only. A secret in the file is ignored.

The operator names the asset. Its value comes from **Credentials** on Super Initialize, as in
[Supply assets from the workflow](configuration.md#supply-assets-from-the-workflow). A workflow can
supply a wrong secret, but it cannot change the address or the rule. Super ignores a secret in Project Settings, and
analyzer rule [SUPER-006](governance.md) warns about one. Messages, status and diagnostics never contain it.

### Private link

Azure Monitor needs a
[data collection endpoint](https://learn.microsoft.com/en-us/azure/azure-monitor/data-collection/data-collection-endpoint-overview)
for a workspace behind a private link.

1. Deploy the template with `privateLink=true`. It adds an endpoint that refuses public networks. The output
   `endpoint` is then its address.
2. Add the endpoint and the workspace to your
   [Azure Monitor Private Link Scope](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/private-link-configure)
   and connect the network of the Robots to it with a private endpoint.
3. Check on a Robot that the host resolves to a private address. The name stays the same as without a private link.

The rule keeps an endpoint of its own. The setting of the data collection endpoint does not cover it, but it also accepts
only identities with the role.

## What arrives

Each record becomes one row. `TimeGenerated` is the time of the action. If that is more than two days ago or more than
one day ahead, Azure Monitor
[replaces it](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/log-standard-columns#timegenerated-column) with the time
of arrival. `EventTime` always keeps the time of the action.

### Columns

Each field of the [record](telemetry/security/1.2.0.md) has a column with its type. `~` stands for `io.github.marius_bughiu.super`.
Super and the template read [the same list](../src/Super.Siem.Activities/tools/sentinel/columns.json).

| Column | Type | Field |
| --- | --- | --- |
| `TimeGenerated` | `datetime` | Set by the rule from `EventTime` |
| `EventTime` | `datetime` | `~.security.time` |
| `EventId` | `string` | `~.security.id` |
| `EventName` | `string` | `~.security.event` |
| `EventCategoryUid` | `long` | `~.security.category_uid` |
| `EventOutcome` | `string` | `~.security.outcome` |
| `EventVersion` | `string` | `~.security.version` |
| `SchemaVersion` | `string` | `~.schema.version` |
| `EventLabel` | `string` | `~.security.label` |
| `EventOmittedFields` | `long` | `~.security.omitted_fields` |
| `WorkflowInstanceId` | `string` | `~.workflow.instance.id` |
| `TraceId` | `string` | `~.trace.id` |
| `JobKey` | `string` | `~.job.key` |
| `ServiceName` | `string` | `service.name` |
| `ServiceVersion` | `string` | `service.version` |
| `HostName` | `string` | `host.name` |
| `UserName` | `string` | `user.name` |
| `ExecutorPid` | `long` | `~.executor.pid` |
| `ExecutorCreationTime` | `datetime` | `~.executor.creation_time` |
| `ExecutorCreationFiletime` | `string` | `~.executor.creation_filetime` |
| `RobotName` | `string` | `~.robot.name` |
| `FolderName` | `string` | `~.folder.name` |
| `TenantName` | `string` | `~.tenant.name` |
| `OrganizationId` | `string` | `~.organization.id` |
| `ActivityId` | `string` | `~.activity.id` |
| `ActivityInstanceId` | `string` | `~.activity.instance.id` |
| `ActivityDisplayName` | `string` | `~.activity.display_name` |
| `ActivityClrType` | `string` | `~.activity.clr_type` |
| `ActivityDurationMs` | `real` | `~.activity.duration_ms` |
| `ExceptionType` | `string` | `exception.type` |
| `ActivityPath` | `string` | `~.activity.path` |
| `ActivityIdRef` | `string` | `~.activity.id_ref` |
| `AgentName` | `string` | `~.agent.name` |
| `AgentSessionId` | `string` | `~.agent.session.id` |
| `AgentToolCallId` | `string` | `~.agent.tool_call.id` |
| `AgentCwd` | `string` | `~.agent.cwd` |
| `AgentGitCommit` | `string` | `~.agent.git.commit` |
| `AgentCommand` | `string` | `~.agent.command` |
| `AgentCommandClass` | `string` | `~.agent.command_class` |
| `AgentDecision` | `string` | `~.agent.decision` |
| `AgentRule` | `string` | `~.agent.rule` |
| `AuditChainId` | `string` | `~.audit.chain.id` |
| `AuditChainSequence` | `long` | `~.audit.chain.sequence` |
| `AuditChainPreviousSha256` | `string` | `~.audit.chain.previous_sha256` |
| `AuditChainCheckpoint` | `string` | `~.audit.chain.checkpoint` |
| `RunSegment` | `long` | `~.run.segment` |
| `AuditChildExecutor` | `boolean` | `~.audit.child_executor` |
| `AuditPreviousChainId` | `string` | `~.audit.previous_chain_id` |
| `AuditLostRecords` | `long` | `~.audit.lost_records` |
| `AuditCheckpointEnd` | `string` | `~.audit.checkpoint.end` |
| `AuditEvidenceId` | `string` | `~.audit.evidence.id` |
| `AuditEvidenceLabel` | `string` | `~.audit.evidence.label` |
| `AuditEvidenceControlId` | `string` | `~.audit.evidence.control_id` |
| `AuditEvidenceInputs` | `string` | `~.audit.evidence.inputs` |
| `AuditEvidenceOutputs` | `string` | `~.audit.evidence.outputs` |
| `AuditEvidenceHashState` | `string` | `~.audit.evidence.hash_state` |
| `AuditEvidenceRedactionId` | `string` | `~.audit.evidence.redaction_id` |
| `AuditEvidenceFile` | `string` | `~.audit.evidence.file` |
| `AuditEvidenceFileName` | `string` | `~.audit.evidence.file_name` |
| `AuditEvidenceSha256` | `string` | `~.audit.evidence.sha256` |
| `AuditEvidenceBytes` | `long` | `~.audit.evidence.bytes` |
| `AuditEvidenceContentType` | `string` | `~.audit.evidence.content_type` |
| `AuditProvenanceKind` | `string` | `~.audit.provenance_kind` |
| `AuditProvenance` | `string` | `~.audit.provenance` |
| `FaultHandled` | `boolean` | `~.fault.handled` |
| `GenAiOperationName` | `string` | `gen_ai.operation.name` |
| `GenAiProviderName` | `string` | `gen_ai.provider.name` |
| `GenAiRequestModel` | `string` | `gen_ai.request.model` |
| `GenAiResponseModel` | `string` | `gen_ai.response.model` |
| `GenAiResponseId` | `string` | `gen_ai.response.id` |
| `GenAiConversationId` | `string` | `gen_ai.conversation.id` |
| `GenAiAgentName` | `string` | `gen_ai.agent.name` |
| `GenAiToolName` | `string` | `gen_ai.tool.name` |
| `GenAiUsageInputTokens` | `long` | `gen_ai.usage.input_tokens` |
| `GenAiUsageOutputTokens` | `long` | `gen_ai.usage.output_tokens` |
| `McpMethodName` | `string` | `mcp.method.name` |
| `AiOutcome` | `string` | `~.ai.outcome` |
| `AiErrorType` | `string` | `~.ai.error_type` |
| `AiDurationMs` | `real` | `~.ai.duration_ms` |
| `AiServer` | `string` | `~.ai.server` |
| `AiInputHash` | `string` | `~.ai.input_hash` |
| `AiOutputHash` | `string` | `~.ai.output_hash` |
| `AiHashState` | `string` | `~.ai.hash_state` |
| `AiRedactionId` | `string` | `~.ai.redaction_id` |
| `AiInputPreview` | `string` | `~.ai.input_preview` |
| `AiOutputPreview` | `string` | `~.ai.output_preview` |
| `AiCostAmount` | `real` | `~.ai.cost_amount` |
| `AiCostCurrency` | `string` | `~.ai.cost_currency` |
| `AiVerdict` | `string` | `~.ai.verdict` |
| `AiDecision` | `string` | `~.ai.decision` |
| `AiDecisionTime` | `datetime` | `~.ai.decision_time` |
| `AiApprover` | `string` | `~.ai.approver` |
| `AiArgumentSha256` | `string` | `~.ai.argument_sha256` |
| `AiOutputSha256` | `string` | `~.ai.output_sha256` |
| `AiBudgetName` | `string` | `~.ai.budget_name` |
| `AiBudgetLimit` | `real` | `~.ai.budget_limit` |
| `AiBudgetUsed` | `real` | `~.ai.budget_used` |
| `AiBudgetAction` | `string` | `~.ai.budget_action` |
| `RunAiCalls` | `long` | `~.run.ai.calls` |
| `RunAiDurationMs` | `real` | `~.run.ai.duration_ms` |
| `RunAiInputTokens` | `long` | `~.run.ai.input_tokens` |
| `RunAiOutputTokens` | `long` | `~.run.ai.output_tokens` |
| `RunAiBudgetUsedUp` | `boolean` | `~.run.ai.budget_used_up` |
| `PolicyId` | `string` | `~.policy.id` |
| `PolicyVersion` | `long` | `~.policy.version` |
| `PolicySha256` | `string` | `~.policy.sha256` |
| `PolicyReason` | `string` | `~.security.policy_reason` |
| `PolicySource` | `string` | `~.security.policy_source` |
| `PolicySubject` | `string` | `~.security.policy_subject` |
| `PolicyApplied` | `string` | `~.security.policy_applied` |
| `PolicyBlocked` | `boolean` | `~.security.policy_blocked` |
| `OrchestratorSource` | `string` | `~.orchestrator.source` |
| `OrchestratorUrl` | `string` | `~.orchestrator.url` |
| `OrchestratorRecordId` | `string` | `~.orchestrator.record_id` |
| `OrchestratorAction` | `string` | `~.orchestrator.action` |
| `OrchestratorComponent` | `string` | `~.orchestrator.component` |
| `OrchestratorService` | `string` | `~.orchestrator.service` |
| `OrchestratorEntityId` | `string` | `~.orchestrator.entity_id` |
| `OrchestratorEntityName` | `string` | `~.orchestrator.entity_name` |
| `OrchestratorMessage` | `string` | `~.orchestrator.message` |
| `OrchestratorUserEmail` | `string` | `~.orchestrator.user_email` |
| `OrchestratorClientIp` | `string` | `~.orchestrator.client_ip` |
| `OrchestratorJobState` | `string` | `~.orchestrator.job_state` |
| `OrchestratorJobSource` | `string` | `~.orchestrator.job_source` |
| `OrchestratorRaw` | `string` | `~.orchestrator.raw` |
| `OrchestratorRawOmitted` | `boolean` | `~.orchestrator.raw_omitted` |
| `ActivityArguments` | `dynamic` | `~.activity.argument.` plus a name |
| `Properties` | `dynamic` | `~.property.` plus a name |
| `AdditionalFields` | `dynamic` | Every other field, under its full name |

Azure Monitor has no column type for GUIDs in the stream of a rule, so they are text. A `real` can round a long decimal
number. A field above 64 KB would lose its end, but a whole record is never larger than that.
Fields of a later version of the record go to `AdditionalFields` until they have a column.

### Query each event once

The function `SuperSecurity` returns all columns and removes [duplicates](#delivery). Always give it a start, and an end if you need one:

```kusto
SuperSecurity(starttime=ago(7d), endtime=ago(1d)) | where EventName == "run.faulted"
```

A filter by `TimeGenerated` behind the function does not replace these parameters. The function would first read and compare
every event in the table, which is slow and
[can be throttled](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/query-optimization#time-span-of-the-processed-query).
The time range that you select in the portal applies too, so it must cover the same days.

### ASIM parsers

The functions `vimAuditEventSuperActivities` and `vimAgentEventSuperActivities` translate events to the
[Advanced Security Information Model](https://learn.microsoft.com/en-us/azure/sentinel/normalization) (ASIM). The same names with
`ASim` in front take no filters. Only events that can fill every mandatory field are in the result:

| Events | Schema | `EventType` | Condition |
| --- | --- | --- | --- |
| `credential.read`, `asset.read`, `secret.read` | [Audit Event](https://learn.microsoft.com/en-us/azure/sentinel/normalization-schema-audit) | `Read` | The input `AssetName` is recorded. Turn on [selected inputs](security-events.md#record-selected-inputs). |
| `run.started` | Audit Event | `Start` | The Robot supplies the process name |
| `run.completed`, `run.faulted` | Audit Event | `Stop` | The Robot supplies the process name |
| `orchestrator.audit`, `orchestrator.organization_audit` | Audit Event | `Create`, `Set` for an update, `Delete` or `Other` | None. The audit of the organization has no name of the object, so `Object` is its area, such as `User`. |
| `ai.call` | [Agent Event](https://learn.microsoft.com/en-us/azure/sentinel/normalization-schema-agent) | The operation, such as `chat`, or `ai.call` if the record names none | None |

The other events have no schema here, because a mandatory field is unknown or would be a guess:

| Events | Closest schema | What is missing |
| --- | --- | --- |
| `process.start`, `code.invoke`, `powershell.invoke`, `python.invoke` | Process Event | ID and command line of the new process |
| `file.write`, `file.move`, `file.delete` | File Event | The full path. The action behind the step is not certain. |
| `http.request` | Web Session | The URL and the result |
| `mail.send` | Email Event | Sender and recipient. It can be a draft. |
| `ai.invoke`, `mcp.invoke` | Agent Event | The record knows the step and nothing about the call |
| `ai.budget`, `ai.usage` | Agent Event | The call. The records are about a limit and about the whole run. |
| `job.created`, `job.started`, `job.completed`, `job.faulted`, `job.stopped` | Audit Event | Nothing. A process with the forwarder would be in the result twice, because it also has `run.started`. |
| `database.execute`, `ui.target`, `business`, `test`, `policy.rejected`, `policy.unavailable`, `policy.gap` | None | |

No event is an alert. A sign-in is in the result only if the audit of Orchestrator reports it. Its `EventType` is `Other`
and its `Operation` is `Login`. Query the other events with [`SuperSecurity`](#query-each-event-once).

`EventResult` follows the [table of outcomes](telemetry/security/1.2.0.md#outcomes). `Closed` is `Success` only for the events in the
first table. Most audits of Orchestrator do not tell whether an action succeeded. Their result is `NA`.
`EventVendor` and `EventProduct` are `UiPath` and `Orchestrator` for them, and `Super` and `Super Activities` for the other events.
Neither pair is in Microsoft's list of vendors.
The parsers do not remove duplicates, because ASIM translates each record on its own. `EventUid` is the ID that Azure gives to each
record, so two copies have different ones. `EventOriginalUid` is the same for both.

To include the parsers in `_Im_AuditEvent` and `_Im_AgentEvent`, add a line to your
[custom unifying parsers](https://learn.microsoft.com/en-us/azure/sentinel/normalization-manage-parsers) `Im_AuditEventCustom` and
`Im_AgentEventCustom`:

```kusto
vimAuditEventSuperActivities(starttime=starttime, endtime=endtime, srcipaddr_has_any_prefix=srcipaddr_has_any_prefix, actorusername_has_any=actorusername_has_any, operation_has_any=operation_has_any, eventtype_in=eventtype_in, eventresult=eventresult, object_has_any=object_has_any, newvalue_has_any=newvalue_has_any, disabled=false, pack=pack)
```

```kusto
vimAgentEventSuperActivities(starttime=starttime, endtime=endtime, agentid_has_any=agentid_has_any, agentname_has_any=agentname_has_any, username_has_any=username_has_any, disabled=false, pack=pack)
```

The [detection rules](../detections/README.md) contain queries for this table and a template that installs them.

## Delivery

A batch leaves after one second or 1,024 records, compressed with gzip, in requests of at most 1 MB before compression. That is the
[limit of the API](https://learn.microsoft.com/en-us/azure/azure-monitor/fundamentals/service-limits#logs-ingestion-api). A rule also
has a limit of 12,000 requests and 2 GB per minute. A job sends up to one small request per second as long as it has events. If more than
about 200 jobs do that at the same time, deploy a second rule with another `ruleName` and give it to a part of the Robots.

Super repeats a request after a network error, after an answer that breaks off and after HTTP 408, 429, 500, 502,
503 and 504. The wait starts at one second and grows to 30 seconds. If Azure asks for a longer one with
`Retry-After`, all requests for events wait, up to five minutes. Attempts for one batch end after ten minutes.
The sign-in follows the same limits, also if the token service or the managed identity endpoint asks for a wait. A token is
used until five minutes before its end.

Only HTTP 204 counts as delivered. It is the one answer that the API documents for success, and a proxy with a sign-in page can
answer every request with HTTP 200. HTTP 400 and 413 cost the events of one request. After 401, 403 and 404 Super leaves out the
rest of the batch and tries again with the next one.

At the end of the run, **all** destinations share one limit, `SUPER_SIEM_FLUSH_TIMEOUT_SECONDS`. The default is
5 seconds. Events that are still waiting then are lost, and the run summary counts them.

**Events can be missing or arrive twice.** Super repeats a request only within the limits above, so events are lost if
Azure stays away for longer. A connection can also break after Azure took the events, and Super then sends them again.
All copies have the same `EventId`. The function [`SuperSecurity`](#query-each-event-once) returns each event once.

### Fields and events that Azure drops

HTTP 204 means that Azure Monitor took the request. It writes the rows later, and nothing tells the sender if that fails:

- A field without a column in the rule is dropped. This happens if the Robots have a newer package than the template.
- A row that the transformation or the table cannot use is dropped.

**Delivered** and the counters of the run summary do not include these losses. To see them, watch the metrics **Logs Rows Dropped per Min**,
**Log Columns Dropped per Min** and **Logs Transformation Errors per Min** of the rule. Turn on its diagnostic setting **Log Errors** as well.
Azure then writes the causes to the table `DCRLogErrors`. See
[Monitor a data collection rule](https://learn.microsoft.com/en-us/azure/azure-monitor/data-collection/data-collection-monitor).

## What it costs

Azure Monitor and Microsoft Sentinel charge for the size of the data in the table. It depends on the number of events, on the length
of their text, on the [table plan](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-platform-logs#table-plans) and on
how long you keep them. gzip saves network traffic and no ingestion costs. This query shows the size for each event:

```kusto
SuperSecurity_CL | where TimeGenerated > ago(7d) | summarize Events = count(), Bytes = sum(_BilledSize) by EventName | order by Bytes desc
```

Turn off in this order what you do not need:

1. `ui.target` and events of your own map for clicks and typing. They can be the most frequent ones. Set the type to `off` in the
   [activity map](security-events.md#change-what-counts-as-an-event).
2. `file.write`, `file.move` and `http.request` of processes that work in loops.
3. [Inputs](security-events.md#record-selected-inputs) and business properties that no query uses.

Keep `credential.read`, `asset.read`, `secret.read`, `process.start`, the events that run code and `run.*`. An event that is off is missing in every
destination. A filter in the rule removes it from Sentinel alone. Add the filter again
after each [update](#update-the-template). The template keeps the table plan **Analytics**. Alerts [do not work](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/data-platform-logs#table-plans) with the plan **Auxiliary**.

## If nothing arrives

Problems never change the outcome of a job. The Robot log names each cause once per run. It never quotes the answer of Azure, because
that can name your subscription.

| Message | What to do |
| --- | --- |
| `Microsoft Sentinel gets no security events in this run` (`SUPER-D014`) | A setting is missing or invalid. The message names it. Other destinations continue. |
| `Microsoft Sentinel gets no security events, because there is no token for it` (`SUPER-D009`) | The sign-in failed. The message names the reason. After `invalid_client` check the secret and its end date. |
| `Microsoft Sentinel refused the token` | HTTP 401. Check the clock of the machine and the tenant of the identity. |
| `Microsoft Sentinel does not allow the identity` | HTTP 403. Check that the object ID in `senderObjectIds` is the one of the service principal. Wait up to 30 minutes after a change. With a private link, check that the Robot reaches the private address. |
| `Microsoft Sentinel does not know the data collection rule` | HTTP 404. Compare the settings with the outputs of the deployment. The rule ID is the immutable one. |
| `Microsoft Sentinel refused the format` | HTTP 400. Deploy the template of the installed package version again. |
| `Microsoft Sentinel or a proxy in front of it refused the size` | HTTP 413. Super stays below the limit of Azure, so look for a lower one in your proxy. |
| `Microsoft Sentinel returned HTTP 429` or another number | Azure is busy or the rule is at its limit. Super repeats the request. |
| `Microsoft Sentinel could not be reached` or `did not answer in time` | Run **Check Super Connections**. Check the firewall, the proxy and the DNS zone of a private link. |
| `Microsoft Sentinel sent no usable answer` | Something else answers, such as a proxy. |
| No message, and **Delivered** is true | Wait 15 minutes for a new table. Then look for [dropped rows](#fields-and-events-that-azure-drops). |
