using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>
/// Changes how much Super records about the activities in its body. Activities before, after and next to
/// the scope keep their own level, whether the body completes, fails or is canceled.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Records the activities in its body at the selected level. Other activities keep their level.")]
public sealed class SetCaptureLevel : NativeActivity, ICaptureLevelScope
{
    private const string DefaultDisplayName = "Set Capture Level";
    internal const string LevelDescription = "Detail that Super records about the activities in the body. " +
        "Inherit keeps the surrounding level. The process override and the machine limit take precedence.";
    internal const string BodyDescription = "Steps recorded at the selected level. A nested Set Capture Level replaces it for its own body.";

    /// <summary>Creates a Set Capture Level activity.</summary>
    public SetCaptureLevel() => DisplayName = DefaultDisplayName;

    /// <summary>
    /// Telemetry level for the body. A fixed value instead of an argument, so it applies equally
    /// in parallel branches and after a persisted workflow resumes.
    /// </summary>
    [Description(LevelDescription)]
    public ActivityTelemetryLevel Level { get; set; }

    /// <summary>Steps recorded at the selected level.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler is null) metadata.AddValidationError($"'{DisplayName}' requires a Body.");
        if (!Enum.IsDefined(Level)) metadata.AddValidationError($"'{DisplayName}' requires a valid Level.");
        SuperExtensions.RegisterConfiguration(metadata);
    }

    // The dispatcher reads the level from the definition. Nothing has to be restored when the body ends.
    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context) => context.ScheduleAction(Body);
}
