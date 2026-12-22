using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Activities.ViewModels.Widgets;

namespace Super.AppInsights.Activities.ViewModels;

/// <summary>
/// Modern Studio designer view-model for <see cref="TrackEvent"/>. Property names/types must match the
/// activity's properties.
/// </summary>
public class TrackEventViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the activity designer with Studio's design services.</summary>
    public TrackEventViewModel(IDesignServices services) : base(services)
    {
    }

    /// <summary>Matches <see cref="TrackEvent.EventName"/>.</summary>
    public DesignInArgument<string> EventName { get; set; } = new DesignInArgument<string>();

    /// <summary>Each row of <see cref="TrackEvent.EventProperties"/> has its own expression.</summary>
    public DesignProperty<Dictionary<string, InArgument>> EventProperties { get; set; } = new();

    /// <summary>Configures the event name and dictionary editor for custom dimensions.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();

        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow. Event Name controls the name sent to Application Insights.";

        EventName.DisplayName = "Event Name";
        EventName.Tooltip = TrackEvent.EventNameDescription;
        EventName.IsRequired = true;
        EventName.IsPrincipal = true;
        EventName.OrderIndex = 0;

        EventProperties.DisplayName = "Event Properties";
        EventProperties.Tooltip = TrackEvent.EventPropertiesDescription;
        EventProperties.IsPrincipal = true;
        EventProperties.OrderIndex = 1;
        EventProperties.Widget = new DefaultWidget
        {
            Type = ViewModelWidgetType.Dictionary,
            Metadata = new()
            {
                [WidgetMetadataConstants.DictionaryCt.WindowTitle] = EventProperties.DisplayName,
                [WidgetMetadataConstants.DictionaryCt.ColumnKeyTitle] = "Key",
                [WidgetMetadataConstants.DictionaryCt.ColumnValueTitle] = "Value"
            }
        };
    }
}
