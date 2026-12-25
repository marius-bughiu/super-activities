using System.Activities;
using System.Runtime.InteropServices;
using Super.Shared;

namespace Super.Extensions;

/// <summary>
/// Identity of one workflow instance. Robot fields are optional. User names, machine names
/// and paths can be sensitive. This snapshot does not contain a reference to the executor.
/// </summary>
/// <remarks>
/// Super Initialize accepts optional Robot, folder, tenant and organization labels from the workflow.
/// These labels are absent after reload. Never use workflow-supplied values to authorize access.
/// </remarks>
#pragma warning disable SUPEREXP001
public sealed class RunContext : IRunContext
#pragma warning restore SUPEREXP001
{
    private readonly JobInformation _job;
    // As the executor reports it, before redaction. Only for a digest, never for a record.
    internal string? ReportedProcessName { get; }
    internal bool WorkflowFileUnchanged { get; }
    // Directories can name accounts and customers. A filtered path no longer has a usable file name.
    internal string? WorkflowFileName => WorkflowFileUnchanged && WorkflowFilePath is { } path &&
        path[(path.LastIndexOfAny(['/', '\\']) + 1)..] is { Length: > 0 } file ? file : null;
    internal RunTrace Trace { get; }
    /// <summary>The operator's policy that applies to this run.</summary>
    internal PolicyStamp? Policy { get; }

    internal RunContext(Guid workflowInstanceId, RunMetadata source, ValueRedaction policy)
    {
        WorkflowInstanceId = workflowInstanceId;
        ProvenanceId = source.ProvenanceId;
        Volume = source.Volume;
        Policy = source.Policy;
        string? Safe(string? value) => value == null ? null : policy.Redact(value);
        _job = source.Job.Filter(Safe);
        ReportedProcessName = source.Job.ProcessName;
        WorkflowFileUnchanged = _job.WorkflowFilePath == source.Job.WorkflowFilePath;
        RobotName = Safe(source.Labels.RobotName);
        FolderName = Safe(source.Labels.FolderName);
        TenantName = Safe(source.Labels.TenantName);
        OrganizationId = ValueRedaction.IsId(source.Labels.OrganizationId) ? source.Labels.OrganizationId : Safe(source.Labels.OrganizationId);
        Trace = source.Trace;
        TraceId = Trace.TraceId;
        Segment = Trace.Segment;
        SegmentId = Trace.SpanId;
        PreviousSegmentId = Trace.Previous?.SpanId;
        MachineName = Safe(source.MachineName);
        UserName = Safe(source.UserName);
        SuperVersion = TryRead(() => SuperAttacher.InformationalVersion(typeof(RunContext).Assembly));
        WorkflowVersion = TryRead(() => SuperAttacher.InformationalVersion(typeof(Activity).Assembly));
    }

    /// <summary>Live automatic activity selection counters for this dispatcher, shared by all sinks.</summary>
    public ActivityVolumeStatistics Volume { get; }

    /// <summary>CoreWF identifier retained across persistence and reload of this workflow instance.</summary>
    public Guid WorkflowInstanceId { get; }
    /// <summary>
    /// Correlation ID reserved before run-start callbacks, even when discovery runs later.
    /// A new host on reload reserves a new ID. Only a registered collector emits a record.
    /// </summary>
    public Guid ProvenanceId { get; }
    /// <summary>
    /// 32 lowercase hex digits. The caller's trace if the job continues one, otherwise the executor
    /// job GUID or a random trace ID.
    /// </summary>
    public string TraceId { get; }
    /// <summary>
    /// Position of this part of a workflow that was persisted and loaded again, starting at one.
    /// Loading the same saved state twice gives both parts the same number.
    /// </summary>
    public int Segment { get; }
    /// <summary>
    /// 16 lowercase hex digits. A workflow derives the ID from the job key, the workflow instance ID and
    /// <see cref="Segment"/>. A coded run has a random ID. Exported traces use it for the job span.
    /// </summary>
    public string SegmentId { get; }
    /// <summary><see cref="SegmentId"/> of the part that saved the workflow, or null in the first part.</summary>
    public string? PreviousSegmentId { get; }
    /// <summary>Nonempty job GUID reported by the executor, or null when unavailable.</summary>
    public Guid? JobId => _job.JobId;
    /// <summary>Name of the automation process running on the Robot, when available.</summary>
    public string? ProcessName => _job.ProcessName;
    /// <summary>Deployed automation process version reported by the executor, when available.</summary>
    public string? ProcessVersion => _job.ProcessVersion;
    /// <summary>Full path of the executing workflow file at initialization, when available.</summary>
    public string? WorkflowFilePath => _job.WorkflowFilePath;
    /// <summary>Project directory reported by the executor, when available.</summary>
    public string? ProjectDirectory => _job.ProjectDirectory;
    /// <summary>Application that initiated the job, such as Studio or Orchestrator, when known.</summary>
    public string? InitiatedBy => _job.InitiatedBy;
    /// <summary>UiPath project compatibility, such as Windows or Portable, when available.</summary>
    public string? TargetFramework => _job.TargetFramework;
    /// <summary>Opaque process key from the executor, when available. Preserve its original text.</summary>
    public string? ProcessKey => _job.ProcessKey;
    /// <summary>Identifier of the workflow project reported by the executor, when available.</summary>
    public string? ProjectId => _job.ProjectId;
    /// <summary>Whether the job resumed after suspension, or null if the executor did not report this flag.</summary>
    public bool? ResumeSuspended => _job.ResumeSuspended;
    /// <summary>Whether this is a child executor, or null if the executor did not report this flag.</summary>
    public bool? IsChildExecutor => _job.IsChildExecutor;

    // Supplied by the workflow. Leave the corresponding V3 and V5 Robot getters unread.
    /// <summary>Optional Robot label supplied to Super Initialize.</summary>
    public string? RobotName { get; }
    /// <summary>Optional folder label supplied to Super Initialize.</summary>
    public string? FolderName { get; }
    /// <summary>Optional tenant label supplied to Super Initialize.</summary>
    public string? TenantName { get; }
    /// <summary>Optional organization identifier supplied to Super Initialize.</summary>
    public string? OrganizationId { get; }

    /// <summary>Local machine name when the process can read it.</summary>
    public string? MachineName { get; }
    /// <summary>Local account name when available. Unattended jobs can run under a service account.</summary>
    public string? UserName { get; }
    /// <summary>Version of the loaded Super.Extensions assembly, when available.</summary>
    public string? SuperVersion { get; }
    /// <summary>Version of the loaded workflow runtime assembly containing <see cref="Activity"/>, when available.</summary>
    public string? WorkflowVersion { get; }
    /// <summary>.NET runtime description from <see cref="RuntimeInformation.FrameworkDescription"/>.</summary>
    public string DotNetVersion { get; } = RuntimeInformation.FrameworkDescription;

    internal static string? TryRead(Func<string> read)
    {
        try { return read(); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }
}

internal readonly record struct RunLabels(string? RobotName, string? FolderName, string? TenantName, string? OrganizationId);

// Keep original inputs only in the dispatcher. No callback snapshot points to this
// object, the executor or an earlier policy. Rebinding must never rehash a token.
internal sealed class RunMetadata
{
    internal Guid ProvenanceId { get; } = Guid.NewGuid();
    internal ActivityVolumeStatistics Volume { get; } = new();
    internal RunTrace Trace { get; } = new();
    internal JobInformation Job { get; set; } = JobInformation.Empty;
    internal RunLabels Labels { get; set; }
    internal PolicyStamp? Policy { get; set; }
    internal string? MachineName { get; } = RunContext.TryRead(() => Environment.MachineName);
    internal string? UserName { get; } = RunContext.TryRead(() => Environment.UserName);
}
