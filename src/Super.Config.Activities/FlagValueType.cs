namespace Super.Config.Activities;

/// <summary>Type of the value of a feature flag.</summary>
public enum FlagValueType
{
    /// <summary>True or false.</summary>
    Boolean,
    /// <summary>Text.</summary>
    String,
    /// <summary>Decimal number.</summary>
    Number,
    /// <summary>JSON text of any value, for example an object.</summary>
    Json
}
