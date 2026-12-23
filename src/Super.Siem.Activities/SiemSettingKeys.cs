namespace Super.Siem.Activities;

/// <summary>Project setting keys shared by Studio and the running workflow.</summary>
public static class SiemSettingKeys
{
    /// <summary>Studio category for security events.</summary>
    public const string Category = "Super.Siem";

    /// <summary>JSON object that maps full activity type names to security events, or to off.</summary>
    public const string ActivityMap = "Super.Siem.ActivityMap";

    /// <summary>Comma-separated names that Send Security Event may record as business properties.</summary>
    public const string Properties = "Super.Siem.Properties";
}
