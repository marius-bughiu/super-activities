using System.Activities;
using System.ComponentModel;
using Super.Extensions;
using UiPath.Robot.Activities.Api;

namespace Super.Testing.Activities;

/// <summary>Compares text or JSON with a golden file of the project.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Compares text or JSON with a golden file next to the project and returns a readable diff.")]
public sealed class VerifySnapshot : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Verify Snapshot";
    private const string Code = "SUPER-D024";
    internal const string ActualDescription = "Text to check. For a .json snapshot also a JToken or a string-keyed dictionary.";
    internal const string SnapshotNameDescription = "File below the snapshot folder, such as invoices/total.json. A name that ends in .json compares the JSON values, any other name the text.";
    internal const string IgnoredPathsDescription = "Values of a .json snapshot to leave out. Use JSON Pointers such as /updatedAt or JSONPath such as $..updatedAt.";
    internal const string IgnoreArrayOrderDescription = "Compare the arrays of a .json snapshot as unordered collections. Off by default.";
    internal const string ScrubPatternsDescription = "Regular expressions for text that changes in each run, such as \\d{4}-\\d{2}-\\d{2}. Each match becomes {scrubbed} in both texts.";
    internal const string ThrowOnMismatchDescription = "Fail with a SnapshotMismatchException if the values differ. Off by default, so that Verify Expression can report the result.";
    internal const string MatchesDescription = "True if the value matches the golden file, or if this run has updated the file.";
    internal const string DiffDescription = "Lines that start with - for the golden file and + for the new value. Empty if they match. The values can be personal data.";
    internal const string UpdatedDescription = "True if this run has written the golden file.";

    /// <summary>Creates the activity with its registered name.</summary>
    public VerifySnapshot() => DisplayName = DefaultDisplayName;

    /// <summary>The value to check.</summary>
    [RequiredArgument, Description(ActualDescription)]
    public InArgument<object> Actual { get; set; } = new();

    /// <summary>Path of the golden file below the snapshot folder.</summary>
    [RequiredArgument, Description(SnapshotNameDescription)]
    public InArgument<string> SnapshotName { get; set; } = new();

    /// <summary>JSON values to leave out.</summary>
    [Description(IgnoredPathsDescription)]
    public InArgument<IEnumerable<string>> IgnoredPaths { get; set; } = new();

    /// <summary>Ignore the order of JSON arrays. Defaults to false.</summary>
    [Description(IgnoreArrayOrderDescription)]
    public InArgument<bool> IgnoreArrayOrder { get; set; } = false;

    /// <summary>Regular expressions for changing text.</summary>
    [Description(ScrubPatternsDescription)]
    public InArgument<IEnumerable<string>> ScrubPatterns { get; set; } = new();

    /// <summary>Throw a <see cref="SnapshotMismatchException"/> on a difference. Defaults to false.</summary>
    [Description(ThrowOnMismatchDescription)]
    public InArgument<bool> ThrowOnMismatch { get; set; } = false;

    /// <summary>Whether the value matches.</summary>
    [Description(MatchesDescription)]
    public OutArgument<bool> Matches { get; set; } = new();

    /// <summary>The differences, one line each.</summary>
    [Description(DiffDescription)]
    public OutArgument<string> Diff { get; set; } = new();

    /// <summary>Whether this run has written the golden file.</summary>
    [Description(UpdatedDescription)]
    public OutArgument<bool> Updated { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var settings = (RunConfiguration)SuperExtensions.SettingsForRun(context);
        var runtime = context.GetExtension<IExecutorRuntime>();
        var job = JobInformation.Read(runtime);
        var file = new SnapshotFile(job.ProjectDirectory is { Length: > 0 } project ? project : Environment.CurrentDirectory,
            Folder(settings), SnapshotName.Get(context));
        var check = SnapshotCheck.Run(file, Actual.Get(context) ?? throw new ArgumentNullException(nameof(Actual)),
            [.. IgnoredPaths.Get(context) ?? []], IgnoreArrayOrder.Get(context), [.. ScrubPatterns.Get(context) ?? []]);
        bool update = !check.Matches && MayUpdate(context, settings, runtime, job);
        if (update)
        {
            file.Write(check.Text);
            SuperExtensions.LogEachDiagnostic(context, Code, $"Verify Snapshot wrote {file.Name}. Review the file and turn off Update snapshots.");
        }
        else if (!check.Matches && ThrowOnMismatch.Get(context))
        {
            throw new SnapshotMismatchException($"The value does not match the snapshot {file.Name}. The Diff property of this exception has the details.", check.Diff);
        }
        Matches.Set(context, check.Matches || update);
        Diff.Set(context, check.Diff);
        Updated.Set(context, update);
    }

    // The global switch turns the settings reader off, but a comparison needs no permission.
    private static string? Folder(RunConfiguration settings) =>
        settings.Disabled ? null : settings.ResolveOptional(TestingSettingKeys.SnapshotFolder);

    // A published project keeps its settings. A run that Orchestrator, the Assistant or a command line started must
    // not change its own expectations. A host without the Robot runtime is a test host.
    private static bool MayUpdate(ActivityContext context, RunConfiguration settings, IExecutorRuntime? runtime, JobInformation job)
    {
        if (!settings.ProjectSwitch(TestingSettingKeys.UpdateSnapshots)) return false;
        if (runtime == null || job.StartedByStudio) return true;
        SuperExtensions.LogDiagnostic(context, Code, "Update snapshots is on, but Studio did not start this run. Verify Snapshot changes no file.");
        return false;
    }
}
