namespace Super.Config.Activities;

/// <summary>Setting keys of the configuration activities. Studio and the running workflow share them.</summary>
public static class ConfigSettingKeys
{
    /// <summary>Studio category for feature flags.</summary>
    public const string Category = "Super.Config";

    /// <summary>Flag definitions in the JSON format of flagd, the path of a file with them or asset:Name.</summary>
    public const string FeatureFlags = "Super.Config.FeatureFlags";
}
