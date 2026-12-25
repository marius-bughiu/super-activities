using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>Snapshot of documented job fields. No reference to the executor survives the read.</summary>
internal sealed class JobInformation
{
    internal static JobInformation Empty { get; } = new();

    private JobInformation() { }

    internal Guid? JobId { get; private init; }
    internal string? ProcessName { get; private init; }
    internal string? ProcessVersion { get; private init; }
    internal string? WorkflowFilePath { get; private init; }
    internal string? InitiatedBy { get; private init; }
    /// <summary>The SDK names Studio, StudioX and StudioPro, and other names for Orchestrator, Assistant and the rest.</summary>
    internal bool StartedByStudio => InitiatedBy?.StartsWith("Studio", StringComparison.Ordinal) == true;
    internal string? ProjectDirectory { get; private init; }
    internal string? TargetFramework { get; private init; }
    internal string? ProcessKey { get; private init; }
    internal string? ProjectId { get; private init; }
    internal bool? ResumeSuspended { get; private init; }
    internal bool? IsChildExecutor { get; private init; }

    internal JobInformation Filter(Func<string?, string?> safe) => this == Empty ? this : new()
    {
        JobId = JobId,
        ProcessName = safe(ProcessName),
        ProcessVersion = safe(ProcessVersion),
        WorkflowFilePath = safe(WorkflowFilePath),
        InitiatedBy = safe(InitiatedBy),
        ProjectDirectory = safe(ProjectDirectory),
        TargetFramework = safe(TargetFramework),
        ProcessKey = safe(ProcessKey),
        ProjectId = safe(ProjectId),
        ResumeSuspended = ResumeSuspended,
        IsChildExecutor = IsChildExecutor
    };

    internal static JobInformation Read(IExecutorRuntime? runtime)
    {
        if (runtime == null || !TryRead(() => runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformation)) ||
            TryRead(() => runtime.RunningJobInformation) is not { } job)
            return Empty;

        // The SDK marks individual getters with FeatureRequirementAttribute. Check each group
        // independently. A higher version does not imply the executor advertises every lower key.
        bool supportsV2 = TryRead(() => runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV2));
        bool supportsV7 = TryRead(() => runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV7));
        bool supportsV8 = TryRead(() => runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV8));
        bool supportsV9 = TryRead(() => runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV9));
        var id = TryRead(() => job.JobId);
        return new JobInformation
        {
            JobId = id == Guid.Empty ? null : id,
            ProcessName = TryRead(() => job.ProcessName),
            ProcessVersion = TryRead(() => job.ProcessVersion),
            WorkflowFilePath = TryRead(() => job.WorkflowFilePath),
            InitiatedBy = supportsV2 ? TryRead(() => job.InitiatedBy) : null,
            ProjectDirectory = supportsV7 ? TryRead(() => job.ProjectDirectory) : null,
            TargetFramework = supportsV8 ? TryRead(() => job.TargetFramework.ToString()) : null,
            ProcessKey = supportsV9 ? TryRead(() => job.ProcessKey) : null,
            ProjectId = supportsV9 ? TryRead(() => job.ProjectId) : null,
            ResumeSuspended = supportsV9 ? TryRead<bool?>(() => job.ResumeSuspended) : null,
            IsChildExecutor = supportsV9 ? TryRead<bool?>(() => job.IsChildExecutor) : null,
        };
    }

    // Keep each optional getter in its own delegate so missing members on older hosts
    // can fail during JIT compilation without losing the other fields.
    private static T? TryRead<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return default; }
    }
}
