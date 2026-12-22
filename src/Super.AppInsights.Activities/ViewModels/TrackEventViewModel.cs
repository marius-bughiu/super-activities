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
    public TrackEventViewModel(IDesignServices services) : base(services)
    {
    }

    /// <summary>Matches <see cref="TrackEvent.EventName"/>.</summary>
    public DesignInArgument<string> EventName { get; set; } = new DesignInArgument<string>();

    /// <summary>Each row of <see cref="TrackEvent.EventProperties"/> has its own expression.</summary>
    public DesignProperty<Dictionary<string, InArgument>> EventProperties { get; set; } = new();

    protected override void InitializeModel()
    {
        base.InitializeModel();

        EventName.DisplayName = "Event Name";
        EventName.Tooltip = "Name of the custom event to send.";
        EventName.IsRequired = true;
        EventName.IsPrincipal = true;
        EventName.OrderIndex = 0;

        EventProperties.DisplayName = "Event Properties";
        EventProperties.Tooltip = "Add custom dimensions as key/value pairs. Keep sensitive data out of values.";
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
