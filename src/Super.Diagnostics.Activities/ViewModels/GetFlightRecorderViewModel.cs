using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Diagnostics.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetFlightRecorder"/>.</summary>
public sealed class GetFlightRecorderViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetFlightRecorderViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for the flight recorder.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="GetFlightRecorder.Json"/>
    public DesignOutArgument<string> Json { get; set; } = new();

    /// <inheritdoc cref="GetFlightRecorder.Count"/>
    public DesignOutArgument<int> Count { get; set; } = new();

    /// <inheritdoc cref="GetFlightRecorder.Dropped"/>
    public DesignOutArgument<long> Dropped { get; set; } = new();

    /// <inheritdoc cref="GetFlightRecorder.Enabled"/>
    public DesignOutArgument<bool> Enabled { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        RecorderDesigner.Initialize(DisplayName, Note);
        RecorderDesigner.Configure(Json, 1, "JSON", GetFlightRecorder.JsonDescription, principal: true);
        RecorderDesigner.Configure(Count, 2, "Count", GetFlightRecorder.CountDescription);
        RecorderDesigner.Configure(Dropped, 3, "Dropped", GetFlightRecorder.DroppedDescription);
        RecorderDesigner.Configure(Enabled, 4, "Enabled", GetFlightRecorder.EnabledDescription, principal: true);
    }
}
