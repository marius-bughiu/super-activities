using System.Activities;
using System.Runtime.InteropServices;
using ActivityTraceId = System.Diagnostics.ActivityTraceId;

namespace Super.Extensions;

/// <summary>
/// Identity of one workflow instance. Robot fields are optional. User names, machine names
/// and paths can be sensitive. This snapshot does not contain a reference to the executor.
/// </summary>
public sealed class RunContext
{
    private readonly JobInformation _job;

    internal RunContext(Guid workflowInstanceId, JobInformation job, string? existingTrace = null,
        RunLabels labels = default)
    {
        WorkflowInstanceId = workflowInstanceId;
        _job = job;
        RobotName = labels.RobotName;
        FolderName = labels.FolderName;
        TenantName = labels.TenantName;
        OrganizationId = labels.OrganizationId;
        // GUID text preserves the displayed order. Guid.ToByteArray would reorder several fields.
        TraceId = job.JobId?.ToString("N") ?? existingTrace ?? ActivityTraceId.CreateRandom().ToHexString();
        MachineName = TryRead(() => Environment.MachineName);
        UserName = TryRead(() => Environment.UserName);
        SuperVersion = TryRead(() => SuperAttacher.InformationalVersion(typeof(RunContext).Assembly));
        WorkflowVersion = TryRead(() => SuperAttacher.InformationalVersion(typeof(Activity).Assembly));
    }

    public Guid WorkflowInstanceId { get; }
    /// <summary>32 lowercase hex digits. The executor job GUID when available, otherwise a random trace ID.</summary>
    public string TraceId { get; }
    public Guid? JobId => _job.JobId;
    public string? ProcessName => _job.ProcessName;
    public string? ProcessVersion => _job.ProcessVersion;
    public string? WorkflowFilePath => _job.WorkflowFilePath;
    public string? ProjectDirectory => _job.ProjectDirectory;
    public string? InitiatedBy => _job.InitiatedBy;
    public string? TargetFramework => _job.TargetFramework;
    public string? ProcessKey => _job.ProcessKey;
    public string? ProjectId => _job.ProjectId;
    public bool? ResumeSuspended => _job.ResumeSuspended;
    public bool? IsChildExecutor => _job.IsChildExecutor;

    // Supplied by the workflow. Leave the corresponding V3 and V5 Robot getters unread.
    public string? RobotName { get; }
    public string? FolderName { get; }
    public string? TenantName { get; }
    public string? OrganizationId { get; }

    public string? MachineName { get; }
    public string? UserName { get; }
    public string? SuperVersion { get; }
    public string? WorkflowVersion { get; }
    public string DotNetVersion { get; } = RuntimeInformation.FrameworkDescription;

    private static string? TryRead(Func<string> read)
    {
        try { return read(); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }
}

internal readonly record struct RunLabels(string? RobotName, string? FolderName, string? TenantName, string? OrganizationId);
