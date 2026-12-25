using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Adds to a counter, such as processed pages. A run sends the sum. Without an active destination for metrics it does
/// nothing.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Adds to a counter, such as processed pages. The job sends the sum.")]
public sealed class IncrementCounter : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Increment Counter";
    internal const string NameDescription = "Fixed name of the counter, such as invoice.pages. Start with a letter and use letters, digits, dots and underscores. Put variable data in attributes.";
    internal const string IncrementDescription = "How much to add. Blank adds 1. A negative number is ignored, because a counter cannot decrease.";
    internal const string UnitDescription = "Optional unit as a UCUM code or a singular noun in braces, such as {page}. A name keeps its unit.";

    /// <summary>Creates the activity for steps of one.</summary>
    public IncrementCounter() => DisplayName = DefaultDisplayName;

    /// <summary>Fixed name of the counter.</summary>
    [Description(NameDescription)]
    public string? CounterName { get; set; }

    /// <summary>How much to add. One by default.</summary>
    [Description(IncrementDescription)]
    public InArgument<double>? Increment { get; set; }

    /// <summary>Optional unit as a UCUM code.</summary>
    [Description(UnitDescription)]
    public string? Unit { get; set; }

    /// <summary>Attributes of the counter. Each row has a fixed name and its own typed input expression.</summary>
    [Description(RecordMetric.AttributesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> Attributes { get; set => field = value ?? new(); } = new();

    /// <summary>Checks the names and the unit and shares the workflow's configuration with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        var increment = new RuntimeArgument(nameof(Increment), typeof(double), ArgumentDirection.In);
        metadata.Bind(Increment, increment);
        metadata.AddArgument(increment);
        AttributeRows.BindMetric(metadata, CounterName, Unit, Attributes);
    }

    /// <summary>Adds to the counter. It never fails the job.</summary>
    protected override void Execute(CodeActivityContext context) => CustomMetrics.Record(context, this, MetricKind.Counter,
        CounterName, Increment?.Expression == null ? 1 : Increment.Get(context), Unit, AttributeRows.Read(Attributes, context));
}
