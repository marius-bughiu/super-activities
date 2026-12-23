namespace Super.DataProtection.Activities;

/// <summary>Which characters <see cref="MaskValue"/> leaves readable.</summary>
public enum MaskFormat
{
    /// <summary>The first six and last four digits of a card number.</summary>
    Card,
    /// <summary>The first character and the domain of an email address.</summary>
    Email,
    /// <summary>The last four digits of a phone number.</summary>
    Phone,
    /// <summary>The groups of a regular expression.</summary>
    Custom
}
