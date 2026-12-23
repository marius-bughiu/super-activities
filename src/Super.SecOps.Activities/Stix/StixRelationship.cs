namespace Super.SecOps.Activities;

/// <summary>A STIX relationship between two objects.</summary>
public sealed record StixRelationship
{
    /// <summary>STIX identifier of the relationship.</summary>
    public string Id { get; init; } = "";
    /// <summary>Type, for example indicates, resolves-to or related-to.</summary>
    public string Type { get; init; } = "";
    /// <summary>Identifier of the object where the relationship starts.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Identifier of the object where the relationship ends.</summary>
    public string TargetId { get; init; } = "";
}
