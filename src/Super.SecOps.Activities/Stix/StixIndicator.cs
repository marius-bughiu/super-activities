namespace Super.SecOps.Activities;

/// <summary>A STIX indicator object, which has a detection pattern and a period in which it is valid.</summary>
public sealed record StixIndicator
{
    /// <summary>STIX identifier.</summary>
    public string Id { get; init; } = "";
    /// <summary>Name, or an empty text.</summary>
    public string Name { get; init; } = "";
    /// <summary>Description, or an empty text.</summary>
    public string Description { get; init; } = "";
    /// <summary>Detection pattern. It is not evaluated.</summary>
    public string Pattern { get; init; } = "";
    /// <summary>Language of the pattern, for example stix, sigma or yara.</summary>
    public string PatternType { get; init; } = "";
    /// <summary>Types of the indicator, for example malicious-activity or benign.</summary>
    public string[] IndicatorTypes { get; init; } = [];
    /// <summary>The value of a STIX pattern that compares one value, for example [url:value = '...']. Null for other patterns.</summary>
    public Indicator? Value { get; init; }
    /// <summary>Start of the period in which the indicator is valid, in UTC.</summary>
    public DateTime? ValidFrom { get; init; }
    /// <summary>End of that period in UTC, or null without an end.</summary>
    public DateTime? ValidUntil { get; init; }
    /// <summary>Confidence of the producer from 0 to 100, or null.</summary>
    public int? Confidence { get; init; }
    /// <summary>True when the producer withdrew the indicator.</summary>
    public bool IsRevoked { get; init; }
    /// <summary>Strictest Traffic Light Protocol label of the object.</summary>
    public TlpLevel Tlp { get; init; }
}
