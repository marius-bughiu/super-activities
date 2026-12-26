namespace Super.Banking.Activities;

/// <summary>Version of the pain.001 message. Ask the bank which one it accepts.</summary>
public enum PainVersion
{
    /// <summary>pain.001.001.09, which the current SEPA guidelines use.</summary>
    V09,
    /// <summary>pain.001.001.03, the version before it.</summary>
    V03
}
