using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AddSpanEvent"/>.</summary>
public sealed class AddSpanEventViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AddSpanEventViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AddSpanEvent.EventName"/>
    public DesignInArgument<string> EventName { get; set; } = new();
    /// <inheritdoc cref="AddSpanEvent.Attributes"/>
    public DesignProperty<Dictionary<string, InArgument>> Attributes { get; set; } = new();

    /// <summary>Shows both properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName);
        SpanDesigner.Configure(EventName, 0, "Event name", AddSpanEvent.EventNameDescription, required: true);
        SpanDesigner.Configure(Attributes, 1, "Attributes", AddSpanEvent.AttributesDescription);
        SpanDesigner.Rows(Attributes);
    }
}
