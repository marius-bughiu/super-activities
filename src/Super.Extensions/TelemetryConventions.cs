namespace Super.Extensions;

/// <summary>Version and location of the Super telemetry schema, independent of package versions.</summary>
public static class TelemetrySchema
{
    public const string Version = "1.0.0";
    public const string Url = "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/telemetry/schemas/" + Version;
    public const string Prefix = "io.github.marius_bughiu.super.";
}

/// <summary>
/// Attribute names shared by telemetry integrations. Declaring a name does not authorize collection.
/// See docs/telemetry/1.0.0.md for types, stability, sources, privacy and destination mappings.
/// </summary>
public static class TelemetryConventions
{
    public const string ServiceName = "service.name";
    public const string ServiceVersion = "service.version";
    public const string ExceptionType = "exception.type";
    public const string ExceptionMessage = "exception.message";
    public const string ErrorType = "error.type";

    public const string SchemaVersion = TelemetrySchema.Prefix + "schema.version";
    public const string JobKey = TelemetrySchema.Prefix + "job.key";
    public const string ProcessKey = TelemetrySchema.Prefix + "process.key";
    public const string FolderId = TelemetrySchema.Prefix + "folder.id";
    public const string FolderName = TelemetrySchema.Prefix + "folder.name";
    public const string TenantName = TelemetrySchema.Prefix + "tenant.name";
    public const string OrganizationId = TelemetrySchema.Prefix + "organization.id";
    public const string RobotName = TelemetrySchema.Prefix + "robot.name";
    public const string HostName = TelemetrySchema.Prefix + "host.name";
    public const string WorkflowInstanceId = TelemetrySchema.Prefix + "workflow.instance.id";
    public const string WorkflowFile = TelemetrySchema.Prefix + "workflow.file";
    public const string TraceId = TelemetrySchema.Prefix + "trace.id";
    public const string RunOutcome = TelemetrySchema.Prefix + "run.outcome";

    public const string ActivityType = TelemetrySchema.Prefix + "activity.type";
    public const string ActivityClrType = TelemetrySchema.Prefix + "activity.clr_type";
    public const string ActivityId = TelemetrySchema.Prefix + "activity.id";
    public const string ActivityInstanceId = TelemetrySchema.Prefix + "activity.instance.id";
    public const string ActivityDisplayName = TelemetrySchema.Prefix + "activity.display_name";
    public const string ActivityState = TelemetrySchema.Prefix + "activity.state";
    public const string ActivityDurationMs = TelemetrySchema.Prefix + "activity.duration_ms";
    public const string Milestone = TelemetrySchema.Prefix + "activity.milestone";
    public const string ArgumentPrefix = TelemetrySchema.Prefix + "activity.argument.";
    public const string PropertyPrefix = TelemetrySchema.Prefix + "property.";
    public const string FaultKind = TelemetrySchema.Prefix + "fault.kind";
    public const string FaultHandled = TelemetrySchema.Prefix + "fault.handled";

    public const string QueueName = TelemetrySchema.Prefix + "queue.name";
    public const string QueueKey = TelemetrySchema.Prefix + "queue.key";
    public const string QueueDefinitionId = TelemetrySchema.Prefix + "queue.definition.id";
    public const string TransactionKey = TelemetrySchema.Prefix + "transaction.key";
    public const string TransactionStatus = TelemetrySchema.Prefix + "transaction.status";
    public const string TransactionRetryNumber = TelemetrySchema.Prefix + "transaction.retry_number";
    public const string TransactionExceptionType = TelemetrySchema.Prefix + "transaction.exception_type";
}
