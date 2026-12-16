using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>
/// Stable keys for the Super Extensions project settings. The same keys register the settings at
/// design time and read their values at runtime.
/// </summary>
public static class SuperExtensionsSettingKeys
{
    public const string Category = "Super.Extensions";

    /// <summary>
    /// Consecutive failures after which an extension is disabled for the rest of the run. Defaults to 10.
    /// </summary>
    public const string FailureThreshold = "Super.Extensions.FailureThreshold";
}

/// <summary>Reads the Super Extensions project settings at runtime.</summary>
internal static class SuperExtensionsSettings
{
    /// <summary>
    /// The configured failure threshold, or <see cref="ExtensionFailureTracker.DefaultThreshold"/> when the
    /// setting is missing, unreadable or below 1.
    /// </summary>
    public static int ReadFailureThreshold(IActivitiesSettingsReader? reader)
    {
        if (reader is null)
        {
            return ExtensionFailureTracker.DefaultThreshold;
        }

        try
        {
            if (reader.TryGetValue(SuperExtensionsSettingKeys.FailureThreshold, out int value) && value > 0)
            {
                return value;
            }
            if (reader.TryGetValue(SuperExtensionsSettingKeys.FailureThreshold, out string text)
                && int.TryParse(text, out var parsed) && parsed > 0)
            {
                return parsed;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // An unreadable setting must not stop the dispatcher from attaching; fall back to the default.
        }

        return ExtensionFailureTracker.DefaultThreshold;
    }
}
