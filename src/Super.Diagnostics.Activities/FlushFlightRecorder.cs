using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Diagnostics.Activities;

/// <summary>Sends a flight recorder snapshot to the selected targets without clearing the recording.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Sends a snapshot to the selected flight recorder targets without clearing the history.")]
public sealed class FlushFlightRecorder : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Flush Flight Recorder";
    internal const string WrittenDescription = "True when at least one target accepted a write or enqueue request, without confirming eventual delivery.";

    /// <summary>Creates a Flush Flight Recorder activity.</summary>
    public FlushFlightRecorder() => DisplayName = DefaultDisplayName;

    /// <summary>True when at least one target accepted a write or enqueue request, without confirming eventual delivery.</summary>
    [Description(WrittenDescription)]
    public OutArgument<bool>? Written { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        bool written = FlightRecorderExtension.Flush(context);
        Written?.Set(context, written);
    }
}
