namespace Super.SecOps.Activities;

/// <summary>An indicator and the list entry that covers it.</summary>
public sealed record IndicatorMatch
{
    /// <summary>The indicator that was checked.</summary>
    public Indicator Indicator { get; init; } = new();

    /// <summary>The list entry as the list has it, for example 203.0.113.0/24.</summary>
    public string Entry { get; init; } = "";

    /// <summary>Zero-based position of the entry in the list or DataTable.</summary>
    public int EntryIndex { get; init; }
}
