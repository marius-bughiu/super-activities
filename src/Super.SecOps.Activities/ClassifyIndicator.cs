using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>Tells which kind of indicator a single text is, for example a cell of a spreadsheet.</summary>
[DisplayName(Name)]
[Description("Tells which kind of indicator one text is and returns its normalized value. Accepts defanged values. Makes no network calls.")]
public sealed class ClassifyIndicator : CodeActivity
{
    internal const string ValueDescription = "One value, live or defanged, for example a cell of a spreadsheet. Text around the indicator makes it unknown.";
    internal const string IsIndicatorDescription = "True if the whole text is one indicator.";
    internal const string IndicatorDescription = "Type, normalized value and hints, or Nothing for an unknown text.";
    private const string Name = "Classify Indicator";

    /// <summary>Creates a Classify Indicator activity.</summary>
    public ClassifyIndicator() => DisplayName = Name;

    /// <summary>The text to classify.</summary>
    [RequiredArgument, Description(ValueDescription)]
    public InArgument<string> Value { get; set; } = new();

    /// <summary>Path of a newer Public Suffix List file.</summary>
    [Description(ExtractIocs.SuffixListPathDescription)]
    public InArgument<string> SuffixListPath { get; set; } = new();

    /// <summary>True if the whole text is one indicator.</summary>
    [Description(IsIndicatorDescription)]
    public OutArgument<bool> IsIndicator { get; set; } = new();

    /// <summary>The indicator, or null.</summary>
    [Description(IndicatorDescription)]
    public OutArgument<Indicator?> Indicator { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var indicator = IndicatorScanner.Classify(Value.Get(context) ?? "", PublicSuffixList.Load(SuffixListPath.Get(context)));
        IsIndicator.Set(context, indicator is not null);
        Indicator.Set(context, indicator);
    }
}
