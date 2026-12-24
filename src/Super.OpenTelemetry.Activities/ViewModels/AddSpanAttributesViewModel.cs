using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AddSpanAttributes"/>.</summary>
public sealed class AddSpanAttributesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AddSpanAttributesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AddSpanAttributes.Attributes"/>
    public DesignProperty<Dictionary<string, InArgument>> Attributes { get; set; } = new();
    /// <inheritdoc cref="AddSpanAttributes.Target"/>
    public DesignProperty<SpanTarget> Target { get; set; } = new();

    /// <summary>Shows both properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName);
        SpanDesigner.Configure(Attributes, 0, "Attributes", AddSpanAttributes.AttributesDescription, required: true);
        SpanDesigner.Rows(Attributes);
        SpanDesigner.Configure(Target, 1, "Target", AddSpanAttributes.TargetDescription);
        SpanDesigner.Choices(Target);
    }
}
