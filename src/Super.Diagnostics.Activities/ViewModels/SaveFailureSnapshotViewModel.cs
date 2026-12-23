using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Diagnostics.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SaveFailureSnapshot"/>.</summary>
public sealed class SaveFailureSnapshotViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SaveFailureSnapshotViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for failure snapshots.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.Failure"/>
    public DesignInArgument<Exception> Failure { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.Variables"/>
    public DesignInArgument<Dictionary<string, object>> Variables { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.ScreenshotReference"/>
    public DesignInArgument<string> ScreenshotReference { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.FilePath"/>
    public DesignOutArgument<string> FilePath { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="SaveFailureSnapshot.Saved"/>
    public DesignOutArgument<bool> Saved { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        RecorderDesigner.Initialize(DisplayName, Note,
            "Before the job starts, set `SUPER_FAILURE_SNAPSHOT=true` and set " +
            "`SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY` to an absolute local directory.");
        RecorderDesigner.Configure(Failure, 1, "Failure", SaveFailureSnapshot.FailureDescription, principal: true);
        RecorderDesigner.Configure(Variables, 2, "Variables", SaveFailureSnapshot.VariablesDescription);
        RecorderDesigner.Configure(ScreenshotReference, 3, "Screenshot reference", SaveFailureSnapshot.ScreenshotReferenceDescription);
        RecorderDesigner.Configure(FilePath, 4, "File path", SaveFailureSnapshot.FilePathDescription, principal: true);
        RecorderDesigner.Configure(Json, 5, "JSON", SaveFailureSnapshot.JsonDescription);
        RecorderDesigner.Configure(Saved, 6, "Saved", SaveFailureSnapshot.SavedDescription, principal: true);
    }
}
