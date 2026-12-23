using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Super.Extensions;

namespace Super.Diagnostics.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SetCaptureLevel"/>.</summary>
public sealed class SetCaptureLevelViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SetCaptureLevelViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SetCaptureLevel.Level"/>
    public DesignProperty<ActivityTelemetryLevel> Level { get; set; } = new();

    /// <inheritdoc cref="SetCaptureLevel.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        RecorderDesigner.DescribeName(DisplayName);
        RecorderDesigner.Configure(Level, 0, "Level", SetCaptureLevel.LevelDescription, principal: true);
        Level.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Level.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value == ActivityTelemetryLevel.SpanWithArguments ? "Span+Arguments" : value.ToString())
            .WithData(Enum.GetValues<ActivityTelemetryLevel>()));
        RecorderDesigner.Configure(Body, 1, "Body", SetCaptureLevel.BodyDescription, principal: true);
        Body.IsRequired = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
    }
}
