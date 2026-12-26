namespace Super.Edi.Activities;

/// <summary>Kind of the X12 acknowledgment.</summary>
public enum X12AcknowledgmentType
{
    /// <summary>The 997 that most industries use.</summary>
    Functional997 = 0,
    /// <summary>The 999 that health care in the United States uses.</summary>
    Implementation999 = 1
}
