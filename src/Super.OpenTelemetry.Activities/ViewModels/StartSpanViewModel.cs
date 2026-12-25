using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Collections.ObjectModel;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="StartSpan"/>.</summary>
public sealed class StartSpanViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public StartSpanViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="StartSpan.Name"/>
    public DesignInArgument<string> Name { get; set; } = new();
    /// <inheritdoc cref="StartSpan.Attributes"/>
    public DesignProperty<Dictionary<string, InArgument>> Attributes { get; set; } = new();
    /// <inheritdoc cref="StartSpan.Kind"/>
    public DesignProperty<SpanKind> Kind { get; set; } = new();
    /// <inheritdoc cref="StartSpan.Activities"/>
    public DesignProperty<Collection<Activity>> Activities { get; set; } = new();

    /// <summary>Shows the name, the attributes and the steps on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName, "The span uses it if Name is empty.");
        SpanDesigner.Configure(Name, 0, "Name", StartSpan.NameDescription, required: true);
        SpanDesigner.Configure(Attributes, 1, "Attributes", StartSpan.AttributesDescription);
        SpanDesigner.Rows(Attributes);
        SpanDesigner.Configure(Kind, 2, "Kind", StartSpan.KindDescription, principal: false);
        SpanDesigner.Choices(Kind);
        SpanDesigner.Configure(Activities, 3, "Activities", StartSpan.ActivitiesDescription);
        Activities.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
    }
}
