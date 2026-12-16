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

    /// <summary>
    /// When true, Super Initialize throws if it can't attach, so the job fails unless a Try Catch handles
    /// it. When false (the default), the workflow runs without extensions and one warning is logged.
    /// </summary>
    public const string FailJobOnAttachFailure = "Super.Extensions.FailJobOnAttachFailure";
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

    /// <summary>Whether a failed attach should fail the job. False when the setting is missing or unreadable.</summary>
    public static bool ReadFailJobOnAttachFailure(IActivitiesSettingsReader? reader)
    {
        if (reader is null)
        {
            return false;
        }

        try
        {
            if (reader.TryGetValue(SuperExtensionsSettingKeys.FailJobOnAttachFailure, out bool value))
            {
                return value;
            }
            return reader.TryGetValue(SuperExtensionsSettingKeys.FailJobOnAttachFailure, out string text)
                && bool.TryParse(text, out var parsed) && parsed;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return false;
        }
    }
}
