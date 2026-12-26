using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Records one value of a metric, such as the amount of an invoice or the length of a list. The values of a run are
/// combined before they leave. Without an active destination for metrics it does nothing.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Records one value of a metric, such as an amount or a duration. The values of a job are combined before they are sent.")]
public sealed class RecordMetric : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Record Metric";
    internal const string NameDescription = "Fixed name of the metric, such as invoice.amount. Start with a letter and use letters, digits, dots and underscores. Put variable data in attributes.";
    internal const string ValueDescription = "The value to record. A value that is not a finite number is ignored.";
    internal const string UnitDescription = "Optional unit as a UCUM code, such as s, By or {invoice}. A name keeps its unit.";
    internal const string InstrumentDescription = "Histogram counts and adds the values and keeps their distribution for percentiles. Gauge keeps only the latest value.";
    internal const string AttributesDescription = "Optional attributes of the value. Every combination of values is a series of its own, so use attributes with few different values. Keep sensitive data out.";

    /// <summary>Creates the activity for a histogram without attributes.</summary>
    public RecordMetric() => DisplayName = DefaultDisplayName;

    /// <summary>Fixed name of the metric.</summary>
    [Description(NameDescription)]
    public string? MetricName { get; set; }

    /// <summary>The value to record.</summary>
    [RequiredArgument]
    [Description(ValueDescription)]
    public InArgument<double>? Value { get; set; }

    /// <summary>Optional unit as a UCUM code.</summary>
    [Description(UnitDescription)]
    public string? Unit { get; set; }

    /// <summary>How the destination combines the values.</summary>
    [Description(InstrumentDescription)]
    public MetricInstrument Instrument { get; set; }

    /// <summary>Attributes of the value. Each row has a fixed name and its own typed input expression.</summary>
    [Description(AttributesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> Attributes { get; set => field = value ?? new(); } = new();

    /// <summary>Checks the names and the unit and shares the workflow's configuration with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        var value = new RuntimeArgument(nameof(Value), typeof(double), ArgumentDirection.In, isRequired: true);
        metadata.Bind(Value, value);
        metadata.AddArgument(value);
        AttributeRows.BindMetric(metadata, MetricName, Unit, Attributes);
        if (!Enum.IsDefined(Instrument)) metadata.AddValidationError("Select a valid instrument.");
    }

    /// <summary>Records the value. It never fails the job.</summary>
    protected override void Execute(CodeActivityContext context) => CustomMetrics.Record(context, this,
        Instrument == MetricInstrument.Gauge ? MetricKind.Gauge : MetricKind.Histogram, MetricName, Value?.Get(context) ?? 0, Unit,
        AttributeRows.Read(Attributes, context));
}
