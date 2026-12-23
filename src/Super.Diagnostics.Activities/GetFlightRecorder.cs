using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>Reads recent activity transitions without writing or clearing the recording.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Reads recent activity transitions and recording counts without sending or clearing the history.")]
public sealed class GetFlightRecorder : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Get Flight Recorder";
    internal const string JsonDescription = "JSON snapshot of recent activity transitions. Empty when the recorder is inactive.";
    internal const string CountDescription = "Number of activity transitions in the snapshot. Zero when the recorder is inactive.";
    internal const string DroppedDescription = "Number of transitions dropped from this workflow’s recording. Zero when the recorder is inactive.";
    internal const string EnabledDescription = "True when this workflow has an active flight recorder.";

    /// <summary>Creates a Get Flight Recorder activity.</summary>
    public GetFlightRecorder() => DisplayName = DefaultDisplayName;

    /// <summary>JSON snapshot of recent activity transitions, or an empty string when inactive.</summary>
    [Description(JsonDescription)]
    public OutArgument<string>? Json { get; set; } = new();

    /// <summary>Number of transitions in the snapshot, or zero when inactive.</summary>
    [Description(CountDescription)]
    public OutArgument<int>? Count { get; set; } = new();

    /// <summary>Number of transitions dropped from the recording, or zero when inactive.</summary>
    [Description(DroppedDescription)]
    public OutArgument<long>? Dropped { get; set; } = new();

    /// <summary>Whether the current workflow has an active recorder.</summary>
    [Description(EnabledDescription)]
    public OutArgument<bool>? Enabled { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var snapshot = FlightRecorderExtension.GetSnapshot(context);
        Json?.Set(context, snapshot?.Json ?? string.Empty);
        Count?.Set(context, snapshot?.Count ?? 0);
        Dropped?.Set(context, snapshot?.Dropped ?? 0);
        Enabled?.Set(context, snapshot != null);
    }
}
