using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>Saves a local JSON snapshot of a workflow failure from a Catch block.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Saves a JSON snapshot of a workflow failure to the configured local directory.")]
public sealed class SaveFailureSnapshot : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Save Failure Snapshot";
    internal const string FailureDescription = "Optional exception caught by the workflow. Bind the exception variable from Catch.";
    internal const string VariablesDescription = "Optional named values to include. Pass only approved variables and leave out secrets.";
    internal const string ScreenshotReferenceDescription = "Optional file name of an existing screenshot. Omit the directory. No image is captured or copied.";
    internal const string FilePathDescription = "Local path to the saved snapshot. Check Saved before using this path.";
    internal const string JsonDescription = "JSON document describing the failure. Treat this output as sensitive diagnostic data.";
    internal const string SavedDescription = "True when the snapshot was saved to a local file.";

    /// <summary>Creates a Save Failure Snapshot activity.</summary>
    public SaveFailureSnapshot() => DisplayName = DefaultDisplayName;

    /// <summary>Optional exception from the workflow's Catch block.</summary>
    [Description(FailureDescription)]
    public InArgument<Exception>? Failure { get; set; } = new();

    /// <summary>Optional dictionary of explicitly selected variable names and values.</summary>
    [Description(VariablesDescription)]
    public InArgument<Dictionary<string, object>>? Variables { get; set; } = new();

    /// <summary>Optional screenshot file name without a directory.</summary>
    [Description(ScreenshotReferenceDescription)]
    public InArgument<string>? ScreenshotReference { get; set; } = new();

    /// <summary>Local path to the saved snapshot.</summary>
    [Description(FilePathDescription)]
    public OutArgument<string>? FilePath { get; set; } = new();

    /// <summary>JSON document describing the failure.</summary>
    [Description(JsonDescription)]
    public OutArgument<string>? Json { get; set; } = new();

    /// <summary>True when the local file was saved.</summary>
    [Description(SavedDescription)]
    public OutArgument<bool>? Saved { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var snapshot = FlightRecorderExtension.SaveFailure(context, Failure?.Get(context),
            Variables?.Get(context), ScreenshotReference?.Get(context));
        FilePath?.Set(context, snapshot.FilePath);
        Json?.Set(context, snapshot.Json);
        Saved?.Set(context, snapshot.Saved);
    }
}
