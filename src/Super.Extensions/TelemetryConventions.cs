namespace Super.Extensions;

/// <summary>Version and location of the Super telemetry schema, independent of package versions.</summary>
public static class TelemetrySchema
{
    /// <summary>Semantic version of the attribute names, types and units used by versioned events.</summary>
    public const string Version = "1.0.0";
    /// <summary>Address of the OpenTelemetry schema file for <see cref="Version"/>.</summary>
    public const string Url = "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/telemetry/schemas/" + Version;
    /// <summary>Namespace for Super-defined attributes, including the trailing dot.</summary>
    public const string Prefix = "io.github.marius_bughiu.super.";
}

/// <summary>
/// Attribute names shared by telemetry integrations. Declaring a name does not authorize collection.
/// Draft names describe proposed fields that the App Insights exporter omits.
/// See docs/telemetry/1.0.0.md for types, stability, sources, privacy and destination mappings.
/// </summary>
public static class TelemetryConventions
{
    /// <summary>Draft mapping of the Robot process name to the OpenTelemetry service name.</summary>
    public const string ServiceName = "service.name";
    /// <summary>Draft mapping of the deployed process version to the OpenTelemetry service version.</summary>
    public const string ServiceVersion = "service.version";
    /// <summary>Draft mapping of the fully qualified exception type to the OpenTelemetry exception event.</summary>
    public const string ExceptionType = "exception.type";
    /// <summary>Draft field for a filtered exception message. The text may still contain sensitive data.</summary>
    public const string ExceptionMessage = "exception.message";
    /// <summary>Draft field for the exception type or bounded failure category of a failed operation.</summary>
    public const string ErrorType = "error.type";

    /// <summary>Dimension carrying <see cref="TelemetrySchema.Version"/> on versioned events.</summary>
    public const string SchemaVersion = TelemetrySchema.Prefix + "schema.version";
    /// <summary>Executor job GUID in hyphenated form. Omit it when <see cref="RunContext.JobId"/> is absent.</summary>
    public const string JobKey = TelemetrySchema.Prefix + "job.key";
    /// <summary>Draft field for the opaque process key supplied by the executor.</summary>
    public const string ProcessKey = TelemetrySchema.Prefix + "process.key";
    /// <summary>Draft field for the numeric folder ID. A folder key is a separate identifier.</summary>
    public const string FolderId = TelemetrySchema.Prefix + "folder.id";
    /// <summary>Draft field for the folder name supplied by the workflow.</summary>
    public const string FolderName = TelemetrySchema.Prefix + "folder.name";
    /// <summary>Draft field for the tenant name supplied by the workflow.</summary>
    public const string TenantName = TelemetrySchema.Prefix + "tenant.name";
    /// <summary>Draft field for the organization ID supplied by the workflow.</summary>
    public const string OrganizationId = TelemetrySchema.Prefix + "organization.id";
    /// <summary>Draft field for the Robot name supplied by the workflow.</summary>
    public const string RobotName = TelemetrySchema.Prefix + "robot.name";
    /// <summary>Draft field for the machine name of the executing host.</summary>
    public const string HostName = TelemetrySchema.Prefix + "host.name";
    /// <summary>CoreWF instance GUID identifying one workflow within a job.</summary>
    public const string WorkflowInstanceId = TelemetrySchema.Prefix + "workflow.instance.id";
    /// <summary>Draft field for the workflow file name with all directory components removed.</summary>
    public const string WorkflowFile = TelemetrySchema.Prefix + "workflow.file";
    /// <summary>Correlation dimension carrying <see cref="RunContext.TraceId"/> when a dispatcher is available.</summary>
    public const string TraceId = TelemetrySchema.Prefix + "trace.id";
    /// <summary>Draft field for the workflow's observed terminal outcome.</summary>
    public const string RunOutcome = TelemetrySchema.Prefix + "run.outcome";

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
    /// <summary>Terminal activity state of Closed, Faulted or Canceled.</summary>
    public const string ActivityState = TelemetrySchema.Prefix + "activity.state";
    /// <summary>Elapsed milliseconds including waits, present only for a valid start and completion pair.</summary>
    public const string ActivityDurationMs = TelemetrySchema.Prefix + "activity.duration_ms";
    /// <summary>Optional filtered label from the matching activity rule.</summary>
    public const string Milestone = TelemetrySchema.Prefix + "activity.milestone";
    /// <summary>Prefix for a captured argument name. Apply capture and redaction rules first.</summary>
    public const string ArgumentPrefix = TelemetrySchema.Prefix + "activity.argument.";
    /// <summary>Prefix for filtered caller properties in versioned events and reserved namespaces in legacy events.</summary>
    public const string PropertyPrefix = TelemetrySchema.Prefix + "property.";
    /// <summary>Draft field classifying a fault as Business or System independently of handling.</summary>
    public const string FaultKind = TelemetrySchema.Prefix + "fault.kind";
    /// <summary>Draft Boolean field reporting whether the workflow handled the fault.</summary>
    public const string FaultHandled = TelemetrySchema.Prefix + "fault.handled";

    /// <summary>Draft field for the queue name from an explicit transaction source.</summary>
    public const string QueueName = TelemetrySchema.Prefix + "queue.name";
    /// <summary>Draft field for the GUID identifying the queue that contains the transaction.</summary>
    public const string QueueKey = TelemetrySchema.Prefix + "queue.key";
    /// <summary>Draft field for the numeric queue definition ID on a queue item.</summary>
    public const string QueueDefinitionId = TelemetrySchema.Prefix + "queue.definition.id";
    /// <summary>Draft field for the queue item's own GUID. Use <see cref="JobKey"/> to correlate jobs.</summary>
    public const string TransactionKey = TelemetrySchema.Prefix + "transaction.key";
    /// <summary>Draft field for the queue item's reported status, independent of the workflow outcome.</summary>
    public const string TransactionStatus = TelemetrySchema.Prefix + "transaction.status";
    /// <summary>Draft field for the retry number supplied by the queue item event.</summary>
    public const string TransactionRetryNumber = TelemetrySchema.Prefix + "transaction.retry_number";
    /// <summary>Draft field for the queue item's processing exception category.</summary>
    public const string TransactionExceptionType = TelemetrySchema.Prefix + "transaction.exception_type";
}
