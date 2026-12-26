namespace Super.Edi.Activities;

/// <summary>Part of the input that becomes one interchange.</summary>
public enum EdiSplitLevel
{
    /// <summary>Every X12 transaction or EDIFACT message.</summary>
    Transaction = 0,
    /// <summary>Every group with its transactions. EDIFACT messages without a group stay together.</summary>
    Group = 1,
    /// <summary>Every interchange of a file that contains several.</summary>
    Interchange = 2
}
