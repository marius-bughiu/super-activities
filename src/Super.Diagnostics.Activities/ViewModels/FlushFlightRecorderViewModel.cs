using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Diagnostics.Activities.ViewModels;

/// <summary>Studio designer for <see cref="FlushFlightRecorder"/>.</summary>
public sealed class FlushFlightRecorderViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public FlushFlightRecorderViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for the flight recorder.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="FlushFlightRecorder.Written"/>
    public DesignOutArgument<bool> Written { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        RecorderDesigner.Initialize(DisplayName, Note);
        RecorderDesigner.Configure(Written, 1, "Written", FlushFlightRecorder.WrittenDescription, principal: true);
    }
}
