using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>
/// Writes indicators as a STIX 2.1 bundle for a threat intelligence platform. The activity sends nothing.
/// </summary>
[DisplayName(Name)]
[Description("Writes indicators as a STIX 2.1 bundle with observables, detection patterns and a Traffic Light Protocol label. Sends nothing.")]
public sealed class BuildStixBundle : CodeActivity
{
    internal const string IndicatorsDescription = "Indicators from Extract IOCs, or a list of texts. Every text must be an indicator.";
    internal const string TlpDescription = "Traffic Light Protocol 2.0 label for every object. None adds no label.";
    internal const string CreatedByDescription = "Optional STIX identifier of your organization, such as identity-- followed by a UUID. Use the same one in every bundle.";
    internal const string ValidFromDescription = "Start of the period in which the indicators are valid. By default now. A time without a zone is local time.";
    internal const string ValidUntilDescription = "End of that period. By default the bundle has none. Addresses often change their owner within days.";
    internal const string BundleDescription = "The bundle as JSON text.";
    private const string Name = "Build STIX Bundle";

    /// <summary>Creates a Build STIX Bundle activity.</summary>
    public BuildStixBundle() => DisplayName = Name;

    /// <summary>Indicators or texts to write.</summary>
    [RequiredArgument, Description(IndicatorsDescription)]
    public InArgument<object> Indicators { get; set; } = new();

    /// <summary>Traffic Light Protocol label.</summary>
    [Description(TlpDescription)]
    public TlpLevel Tlp { get; set; }

    /// <summary>STIX identifier of the producer.</summary>
    [Description(CreatedByDescription)]
    public InArgument<string> CreatedBy { get; set; } = new();

    /// <summary>Start of the validity.</summary>
    [Description(ValidFromDescription)]
    public InArgument<DateTime> ValidFrom { get; set; } = new();

    /// <summary>End of the validity.</summary>
    [Description(ValidUntilDescription)]
    public InArgument<DateTime> ValidUntil { get; set; } = new();

    /// <summary>The bundle as JSON text.</summary>
    [Description(BundleDescription)]
    public OutArgument<string> Bundle { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var now = DateTime.UtcNow;
        var from = StixFormat.Round(ValidFrom.Get(context) is var start && start == default ? now : start.ToUniversalTime());
        DateTime? until = ValidUntil.Get(context) is var end && end == default ? null : StixFormat.Round(end.ToUniversalTime());
        if (until <= from)
            throw new ArgumentException("Valid until must be later than Valid from. The bundle has both times in milliseconds.");
        string? createdBy = CreatedBy.Get(context);
        if (string.IsNullOrWhiteSpace(createdBy))
            createdBy = null;
        else if (!StixFormat.IsIdentity(createdBy))
            throw new ArgumentException("Created by must be a STIX identifier with a UUID of version 1 to 5, such as identity--c3f2a1b0-5d5e-4e0f-9f34-6d0f5f2b7a11.");
        if (!Enum.IsDefined(Tlp))
            throw new ArgumentException("The TLP label is unknown.");
        // A workflow can also create an indicator itself, so its value is checked like a text.
        var indicators = IndicatorInput.Read(Indicators.Get(context), "Indicators").Select(static one => (one.Item is Indicator typed
            ? IndicatorScanner.Read(typed.Type, typed.Normalized ?? "", PublicSuffixList.Bundled)
            : IndicatorScanner.Classify((string)one.Item, PublicSuffixList.Bundled))
            ?? throw new ArgumentException($"Item {one.Index} of Indicators is no {(one.Item is Indicator { Type: var type } ? $"valid {type} value" : "indicator")}. The first item has the number 0."));
        Bundle.Set(context, StixWriter.Write(indicators, new(Tlp, createdBy, now, from, until)));
    }
}
