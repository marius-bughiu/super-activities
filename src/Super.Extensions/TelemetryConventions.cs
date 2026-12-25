namespace Super.Extensions;

/// <summary>Version and location of the Super telemetry schema, independent of package versions.</summary>
public static class TelemetrySchema
{
    /// <summary>Semantic version of the attribute names, types and units used by versioned events.</summary>
    public const string Version = Shared.SecurityEnvelope.TelemetryVersion;
    /// <summary>Address of the OpenTelemetry schema file for <see cref="Version"/>.</summary>
    public const string Url = "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/telemetry/schemas/" + Version;
    /// <summary>Namespace for Super-defined attributes, including the trailing dot.</summary>
    public const string Prefix = Shared.SecurityEnvelope.Prefix;
}

/// <summary>
/// Attribute names shared by telemetry integrations. Declaring a name does not authorize collection.
/// Traces use the resource and span fields. Draft names describe proposed fields that no exporter sends, except
/// <see cref="QueueName"/> in Application Insights.
/// See docs/telemetry/1.2.0.md for types, stability, sources, privacy and destination mappings.
/// </summary>
public static class TelemetryConventions
{
    /// <summary>Robot process name, unless the operator configures another OpenTelemetry service name.</summary>
    public const string ServiceName = "service.name";
    /// <summary>Deployed process version.</summary>
    public const string ServiceVersion = "service.version";
    /// <summary>Executor job GUID, or a random ID for a run without a job.</summary>
    public const string ServiceInstanceId = "service.instance.id";
    /// <summary>Machine name of the executing host.</summary>
    public const string HostName = "host.name";
    /// <summary>Fully qualified exception type on the exception event of the span where a fault started.</summary>
    public const string ExceptionType = "exception.type";
    /// <summary>Filtered exception message, exported only after opt-in. The text may still contain sensitive data.</summary>
    public const string ExceptionMessage = "exception.message";
    /// <summary>Exception type or bounded failure category of a failed span.</summary>
    public const string ErrorType = "error.type";

    /// <summary>Always <c>uipath_orchestrator</c>, on the span of an activity that processes linked queue items.</summary>
    public const string MessagingSystemName = "messaging.system.name";
    /// <summary>Always <c>process</c> on a consumer span.</summary>
    public const string MessagingOperationName = "messaging.operation.name";
    /// <summary>Always <c>process</c> on a consumer span.</summary>
    public const string MessagingOperationType = "messaging.operation.type";
    /// <summary>Filtered queue name that the workflow supplied to Link Trace From Item.</summary>
    public const string MessagingDestinationName = "messaging.destination.name";
    /// <summary>
    /// Filtered ID of the queue item that the workflow supplied. A span with several links has it on each link.
    /// </summary>
    public const string MessagingMessageId = "messaging.message.id";

    /// <summary>Dimension carrying <see cref="TelemetrySchema.Version"/> on versioned events.</summary>
    public const string SchemaVersion = TelemetrySchema.Prefix + "schema.version";
    /// <summary>Executor job GUID in hyphenated form. Omit it when <see cref="RunContext.JobId"/> is absent.</summary>
    public const string JobKey = TelemetrySchema.Prefix + "job.key";
    /// <summary>Opaque process key supplied by the executor.</summary>
    public const string ProcessKey = TelemetrySchema.Prefix + "process.key";
    /// <summary>Draft field for the numeric folder ID. A folder key is a separate identifier.</summary>
    public const string FolderId = TelemetrySchema.Prefix + "folder.id";
    /// <summary>Folder name supplied by the workflow.</summary>
    public const string FolderName = TelemetrySchema.Prefix + "folder.name";
    /// <summary>Tenant name supplied by the workflow.</summary>
    public const string TenantName = TelemetrySchema.Prefix + "tenant.name";
    /// <summary>Organization ID supplied by the workflow.</summary>
    public const string OrganizationId = TelemetrySchema.Prefix + "organization.id";
    /// <summary>Robot name supplied by the workflow.</summary>
    public const string RobotName = TelemetrySchema.Prefix + "robot.name";
    /// <summary>CoreWF instance GUID identifying one workflow within a job.</summary>
    public const string WorkflowInstanceId = TelemetrySchema.Prefix + "workflow.instance.id";
    /// <summary>Workflow file name with all directory components removed.</summary>
    public const string WorkflowFile = TelemetrySchema.Prefix + "workflow.file";
    /// <summary>Correlation dimension carrying <see cref="RunContext.TraceId"/> when a dispatcher is available.</summary>
    public const string TraceId = TelemetrySchema.Prefix + "trace.id";
    /// <summary>The workflow's observed terminal outcome, absent without a terminal record.</summary>
    public const string RunOutcome = TelemetrySchema.Prefix + "run.outcome";
    /// <summary>Position of this part of a job that was suspended, starting at one. Absent if the job ran in one part.</summary>
    public const string RunSegment = TelemetrySchema.Prefix + "run.segment";
    /// <summary>True on the span of a part that ended because the host saved the workflow and released it.</summary>
    public const string RunSuspended = TelemetrySchema.Prefix + "run.suspended";
    /// <summary>ID of the operator's signed policy that applied to the run. Absent without a policy.</summary>
    public const string PolicyId = TelemetrySchema.Prefix + "policy.id";
    /// <summary>Version number of that policy.</summary>
    public const string PolicyVersion = TelemetrySchema.Prefix + "policy.version";
    /// <summary>SHA-256 of the policy file that its author signed, in lowercase hexadecimal.</summary>
    public const string PolicySha256 = TelemetrySchema.Prefix + "policy.sha256";
    /// <summary>JSON document of the run summary, the same text as in the summary record.</summary>
    public const string RunSummary = TelemetrySchema.Prefix + "run.summary";
    /// <summary>Activities that started in this part of the run, whatever the volume policy selected.</summary>
    public const string RunActivitiesExecuted = TelemetrySchema.Prefix + "run.activities.executed";
    /// <summary>Started activities that ended Faulted.</summary>
    public const string RunActivitiesFaulted = TelemetrySchema.Prefix + "run.activities.faulted";
    /// <summary>Started activities that ended Canceled.</summary>
    public const string RunActivitiesCanceled = TelemetrySchema.Prefix + "run.activities.canceled";
    /// <summary>Attempts after the first one in Retry Scope and Retry With Backoff.</summary>
    public const string RunActivitiesRetried = TelemetrySchema.Prefix + "run.activities.retried";
    /// <summary>Exceptions that a handler in the workflow recovered from. Absent if the run did not record faults.</summary>
    public const string RunExceptionsHandled = TelemetrySchema.Prefix + "run.exceptions.handled";
    /// <summary>Exceptions that no handler recovered from. Absent if the run did not record faults.</summary>
    public const string RunExceptionsUnhandled = TelemetrySchema.Prefix + "run.exceptions.unhandled";
    /// <summary>Queue transactions set to Successful. Absent if no transaction was observed.</summary>
    public const string RunTransactionsSuccessful = TelemetrySchema.Prefix + "run.transactions.successful";
    /// <summary>Queue transactions set to Failed with a business error. Absent if no transaction was observed.</summary>
    public const string RunTransactionsFailedBusiness = TelemetrySchema.Prefix + "run.transactions.failed_business";
    /// <summary>Queue transactions set to Failed with an application error. Absent if no transaction was observed.</summary>
    public const string RunTransactionsFailedApplication = TelemetrySchema.Prefix + "run.transactions.failed_application";
    /// <summary>Queue transactions whose status only an expression knows. Absent if no transaction was observed.</summary>
    public const string RunTransactionsUnknown = TelemetrySchema.Prefix + "run.transactions.unknown";
    /// <summary>Events that the run's sinks rejected before the summary was sent.</summary>
    public const string RunSinksDropped = TelemetrySchema.Prefix + "run.sinks.dropped";
    /// <summary>Events that the run's sinks failed to deliver before the summary was sent.</summary>
    public const string RunSinksFailed = TelemetrySchema.Prefix + "run.sinks.failed";
    /// <summary>AI calls that Super counted. All <c>run.ai</c> values are estimates and not billing data.</summary>
    public const string RunAiCalls = TelemetrySchema.Prefix + "run.ai.calls";
    /// <summary>Total duration of the counted AI calls.</summary>
    public const string RunAiDurationMs = TelemetrySchema.Prefix + "run.ai.duration_ms";
    /// <summary>Input tokens that the providers reported.</summary>
    public const string RunAiInputTokens = TelemetrySchema.Prefix + "run.ai.input_tokens";
    /// <summary>Output tokens that the providers reported.</summary>
    public const string RunAiOutputTokens = TelemetrySchema.Prefix + "run.ai.output_tokens";
    /// <summary>Prefix before a UiPath unit code in lower case, for estimated consumption in that unit.</summary>
    public const string RunAiUnitsPrefix = TelemetrySchema.Prefix + "run.ai.units.";
    /// <summary>Prefix before a currency code in lower case, for the costs that the callers reported.</summary>
    public const string RunAiCostPrefix = TelemetrySchema.Prefix + "run.ai.cost.";
    /// <summary>Whether a budget was used up when the run ended. Absent without a budget.</summary>
    public const string RunAiBudgetUsedUp = TelemetrySchema.Prefix + "run.ai.budget_used_up";

    /// <summary>Innermost CLR activity type name without namespace, generic arguments or arity.</summary>
    public const string ActivityType = TelemetrySchema.Prefix + "activity.type";
    /// <summary>Full CLR activity type name reported by CoreWF.</summary>
    public const string ActivityClrType = TelemetrySchema.Prefix + "activity.clr_type";
    /// <summary>Activity definition ID shared by repeated executions in the same workflow.</summary>
    public const string ActivityId = TelemetrySchema.Prefix + "activity.id";
    /// <summary>ID of one execution of an activity within the workflow instance.</summary>
    public const string ActivityInstanceId = TelemetrySchema.Prefix + "activity.instance.id";
    /// <summary>Display name of the activity in the workflow.</summary>
    public const string ActivityDisplayName = TelemetrySchema.Prefix + "activity.display_name";
    /// <summary>
    /// Terminal activity state of Closed, Faulted or Canceled. The span of an unfinished activity has
    /// Executing, or Scheduled if the activity had not started.
    /// </summary>
    public const string ActivityState = TelemetrySchema.Prefix + "activity.state";
    /// <summary>False on the span of an activity that never ran, although its inputs were evaluated or one failed. Otherwise absent.</summary>
    public const string ActivityStarted = TelemetrySchema.Prefix + "activity.started";
    /// <summary>Elapsed milliseconds including waits, present only for a valid start and completion pair.</summary>
    public const string ActivityDurationMs = TelemetrySchema.Prefix + "activity.duration_ms";
    /// <summary>Optional filtered label from the matching activity rule.</summary>
    public const string Milestone = TelemetrySchema.Prefix + "activity.milestone";
    /// <summary>Prefix for a captured argument name. Apply capture and redaction rules first.</summary>
    public const string ArgumentPrefix = TelemetrySchema.Prefix + "activity.argument.";
    /// <summary>Prefix for filtered caller properties in versioned events and reserved namespaces in legacy events.</summary>
    public const string PropertyPrefix = TelemetrySchema.Prefix + "property.";
    /// <summary>Classifies a fault as Business or System independently of handling.</summary>
    public const string FaultKind = TelemetrySchema.Prefix + "fault.kind";
    /// <summary>Boolean field reporting whether the workflow handled the fault.</summary>
    public const string FaultHandled = TelemetrySchema.Prefix + "fault.handled";

    /// <summary>Draft field for the queue name. Application Insights gets it instead of <see cref="MessagingDestinationName"/>.</summary>
    public const string QueueName = TelemetrySchema.Prefix + "queue.name";
    /// <summary>Draft field for the GUID identifying the queue that contains the transaction.</summary>
    public const string QueueKey = TelemetrySchema.Prefix + "queue.key";
    /// <summary>Draft field for the numeric queue definition ID on a queue item.</summary>
    public const string QueueDefinitionId = TelemetrySchema.Prefix + "queue.definition.id";
    /// <summary>Draft field for the queue item's own GUID. Use <see cref="JobKey"/> to correlate jobs.</summary>
    public const string TransactionKey = TelemetrySchema.Prefix + "transaction.key";
    /// <summary>
    /// Status that a Set Transaction Status activity assigned. Metrics have it. As a field of another record it is a draft.
    /// </summary>
    public const string TransactionStatus = TelemetrySchema.Prefix + "transaction.status";
    /// <summary>Draft field for the retry number supplied by the queue item event.</summary>
    public const string TransactionRetryNumber = TelemetrySchema.Prefix + "transaction.retry_number";
    /// <summary>
    /// Error type of a failed queue transaction, Business or Application. Metrics have it. As a field of another record it is a draft.
    /// </summary>
    public const string TransactionExceptionType = TelemetrySchema.Prefix + "transaction.exception_type";

    /// <summary>Histogram of the seconds that activities took, by type, state and workflow file.</summary>
    public const string MetricActivityDuration = TelemetrySchema.Prefix + "activity.duration";
    /// <summary>Counter of exceptions at the activity that raised them, by exception and activity type.</summary>
    public const string MetricActivityFaults = TelemetrySchema.Prefix + "activity.faults";
    /// <summary>Histogram of the seconds that each part of a run took, by outcome and workflow file.</summary>
    public const string MetricJobDuration = TelemetrySchema.Prefix + "job.duration";
    /// <summary>Histogram of the seconds from Get Transaction Item to Set Transaction Status, by queue and status.</summary>
    public const string MetricTransactionDuration = TelemetrySchema.Prefix + "transaction.duration";
    /// <summary>Counter of queue transactions that got a status, by queue and status.</summary>
    public const string MetricTransactionsCompleted = TelemetrySchema.Prefix + "transactions.completed";
    /// <summary>Counter of the attempts of Retry Scope and Retry With Backoff.</summary>
    public const string MetricRetryAttempts = TelemetrySchema.Prefix + "retry.attempts";
    /// <summary>False for the first attempt of a retry scope and true for every further one.</summary>
    public const string RetryRepeated = TelemetrySchema.Prefix + "retry.repeated";
}
