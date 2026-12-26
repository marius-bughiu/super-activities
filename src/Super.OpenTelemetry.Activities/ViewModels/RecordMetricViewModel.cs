using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RecordMetric"/>.</summary>
public sealed class RecordMetricViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RecordMetricViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RecordMetric.MetricName"/>
    public DesignProperty<string> MetricName { get; set; } = new();
    /// <inheritdoc cref="RecordMetric.Value"/>
    public DesignInArgument<double> Value { get; set; } = new();
    /// <inheritdoc cref="RecordMetric.Instrument"/>
    public DesignProperty<MetricInstrument> Instrument { get; set; } = new();
    /// <inheritdoc cref="RecordMetric.Unit"/>
    public DesignProperty<string> Unit { get; set; } = new();
    /// <inheritdoc cref="RecordMetric.Attributes"/>
    public DesignProperty<Dictionary<string, InArgument>> Attributes { get; set; } = new();

    /// <summary>Shows the name, the value and the attributes on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName, "Its span has this name.");
        SpanDesigner.Configure(MetricName, 0, "Name", RecordMetric.NameDescription, required: true);
        SpanDesigner.Configure(Value, 1, "Value", RecordMetric.ValueDescription, required: true);
        SpanDesigner.Configure(Instrument, 2, "Instrument", RecordMetric.InstrumentDescription);
        SpanDesigner.Choices(Instrument);
        SpanDesigner.Configure(Attributes, 3, "Attributes", RecordMetric.AttributesDescription);
        SpanDesigner.Rows(Attributes);
        SpanDesigner.Configure(Unit, 4, "Unit", RecordMetric.UnitDescription, principal: false);
    }
}
