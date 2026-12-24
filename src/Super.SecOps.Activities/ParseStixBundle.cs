using System.Activities;
using System.ComponentModel;

namespace Super.SecOps.Activities;

/// <summary>Reads indicators, observables and relationships from a STIX 2.1 bundle or a TAXII 2.1 response.</summary>
[DisplayName(Name)]
[Description("Reads values, detection patterns and relationships from a STIX 2.1 bundle. Opens no link and evaluates no pattern.")]
public sealed class ParseStixBundle : CodeActivity
{
    internal const string BundleDescription = "JSON text of a STIX 2.1 bundle or of the objects that a TAXII 2.1 server returned, up to 50,000,000 characters.";
    internal const string IndicatorsDescription = "Distinct values of observables, simple patterns, vulnerabilities and techniques. Leaves out values whose indicators are all revoked or benign.";
    internal const string PatternsDescription = "Every indicator object in its latest version with its pattern and validity, including revoked and expired ones.";
    internal const string RelationshipsDescription = "The relationships between objects.";
    internal const string TlpDescription = "Strictest Traffic Light Protocol label in the bundle, including labels for single properties. TLP 1.0 labels count as their 2.0 successors.";
    internal const string SkippedIdsDescription = "Identifiers of objects that the other outputs do not show, such as reports and malware.";
    private const string Name = "Parse STIX Bundle";

    /// <summary>Creates a Parse STIX Bundle activity.</summary>
    public ParseStixBundle() => DisplayName = Name;

    /// <summary>JSON text of the bundle.</summary>
    [RequiredArgument, Description(BundleDescription)]
    public InArgument<string> Bundle { get; set; } = new();

    /// <summary>Distinct values in the bundle.</summary>
    [Description(IndicatorsDescription)]
    public OutArgument<Indicator[]> Indicators { get; set; } = new();

    /// <summary>Every indicator object.</summary>
    [Description(PatternsDescription)]
    public OutArgument<StixIndicator[]> Patterns { get; set; } = new();

    /// <summary>Relationships between objects.</summary>
    [Description(RelationshipsDescription)]
    public OutArgument<StixRelationship[]> Relationships { get; set; } = new();

    /// <summary>Strictest Traffic Light Protocol label.</summary>
    [Description(TlpDescription)]
    public OutArgument<TlpLevel> Tlp { get; set; } = new();

    /// <summary>Identifiers of objects without an output.</summary>
    [Description(SkippedIdsDescription)]
    public OutArgument<string[]> SkippedIds { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var content = StixReader.Read(Bundle.Get(context));
        Indicators.Set(context, content.Indicators);
        Patterns.Set(context, content.Patterns);
        Relationships.Set(context, content.Relationships);
        Tlp.Set(context, content.Tlp);
        SkippedIds.Set(context, content.SkippedIds);
    }
}
