using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.OpenTelemetry.Activities.ViewModels;

/// <summary>Studio designer for <see cref="IncrementCounter"/>.</summary>
public sealed class IncrementCounterViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public IncrementCounterViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="IncrementCounter.CounterName"/>
    public DesignProperty<string> CounterName { get; set; } = new();
    /// <inheritdoc cref="IncrementCounter.Increment"/>
    public DesignInArgument<double> Increment { get; set; } = new();
    /// <inheritdoc cref="IncrementCounter.Unit"/>
    public DesignProperty<string> Unit { get; set; } = new();
    /// <inheritdoc cref="IncrementCounter.Attributes"/>
    public DesignProperty<Dictionary<string, InArgument>> Attributes { get; set; } = new();

    /// <summary>Shows the name, the value and the attributes on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SpanDesigner.DescribeName(DisplayName, "Its span has this name.");
        SpanDesigner.Configure(CounterName, 0, "Name", IncrementCounter.NameDescription, required: true);
        SpanDesigner.Configure(Increment, 1, "Increment", IncrementCounter.IncrementDescription);
        SpanDesigner.Configure(Attributes, 2, "Attributes", RecordMetric.AttributesDescription);
        SpanDesigner.Rows(Attributes);
        SpanDesigner.Configure(Unit, 3, "Unit", IncrementCounter.UnitDescription, principal: false);
    }
}
