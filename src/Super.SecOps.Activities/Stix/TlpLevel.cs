namespace Super.SecOps.Activities;

/// <summary>Traffic Light Protocol 2.0 label, from the least to the most restricted.</summary>
public enum TlpLevel
{
    /// <summary>No label.</summary>
    None,
    /// <summary>TLP:CLEAR. No limit on sharing.</summary>
    Clear,
    /// <summary>TLP:GREEN. For the community of the recipient.</summary>
    Green,
    /// <summary>TLP:AMBER. For the organization of the recipient and its clients.</summary>
    Amber,
    /// <summary>TLP:AMBER+STRICT. For the organization of the recipient only.</summary>
    AmberStrict,
    /// <summary>TLP:RED. For the named recipients only.</summary>
    Red
}
