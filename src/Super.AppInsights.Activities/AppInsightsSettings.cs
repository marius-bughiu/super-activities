using System.Globalization;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>
/// App Insights configuration. The connection string is a single setting. UiPath project settings
/// already track separate debug/runtime values for it, and the runtime reader returns the value for
/// the current execution mode.
/// </summary>
public sealed class AppInsightsSettings
{
    internal const int DefaultFlushTimeoutSeconds = 5;
    private int _flushTimeoutSeconds = DefaultFlushTimeoutSeconds;

    /// <summary>Application Insights connection string or legacy instrumentation key. The 1.0.1 property name is retained.</summary>
    public string? InstrumentationKey { get; set; }

    /// <summary>ConnectionString, ManagedIdentity or ServicePrincipal.</summary>
    public string Authentication { get; set; } = "ConnectionString";

    /// <summary>Directory tenant ID for service principal authentication.</summary>
    public string? TenantId { get; set; }

    /// <summary>Application client ID or the client ID of a user-assigned managed identity.</summary>
    public string? ClientId { get; set; }

    /// <summary>Allow Azure Monitor to persist unsent telemetry locally for retry.</summary>
    public bool OfflineStorage { get; set; }

    /// <summary>Whether telemetry is sent at all. Defaults to <c>true</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Include each activity's argument values in its telemetry.</summary>
    public bool CaptureArguments { get; set; }

    /// <summary>Include the filtered message of each exception. Defaults to a fixed text.</summary>
    public bool CaptureExceptionMessages { get; set; }

    /// <summary>
    /// Also send the custom event per activity of version 1. Turn this on while queries and alerts still read
    /// <c>customEvents</c>. The 3.0 release removes it.
    /// </summary>
    public bool LegacyEvents { get; set; }

    /// <summary>Use versioned custom dimension names and include the job ID when available. Defaults to legacy names.</summary>
    public bool UseVersionedDimensions { get; set; }

    /// <summary>Name of the custom event per activity while legacy events are on. Defaults to "Activity".</summary>
    public string EventName { get; set; } = "Activity";

    /// <summary>Maximum time to wait for a flush, in seconds. Values outside 1–30 fall back to 5.</summary>
    public int FlushTimeoutSeconds
    {
        get => _flushTimeoutSeconds;
        set => _flushTimeoutSeconds = IsValidFlushTimeout(value) ? value : DefaultFlushTimeoutSeconds;
    }

    internal static bool IsValidFlushTimeout(int seconds) => seconds is >= 1 and <= 30;

    /// <summary>
    /// Builds settings from the UiPath project settings reader (the value configured in Studio's
    /// Project Settings under the "App Insights" category). The reader is provided by the Robot host
    /// at runtime via <c>context.GetExtension&lt;IActivitiesSettingsReader&gt;()</c>.
    /// </summary>
    public static AppInsightsSettings FromProjectSettings(IActivitiesSettingsReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var settings = new AppInsightsSettings
        {
            InstrumentationKey = reader.TryGetValue(AppInsightsSettingKeys.InstrumentationKey, out string value) ? value : null,
            Authentication = reader.TryGetValue(AppInsightsSettingKeys.Authentication, out string mode) ? mode : "ConnectionString",
            TenantId = reader.TryGetValue(AppInsightsSettingKeys.TenantId, out string tenant) ? tenant : null,
            ClientId = reader.TryGetValue(AppInsightsSettingKeys.ClientId, out string client) ? client : null,
            OfflineStorage = ReadBool(reader, AppInsightsSettingKeys.OfflineStorage, defaultValue: false),
            Enabled = ReadBool(reader, AppInsightsSettingKeys.Enabled, defaultValue: true),
            CaptureArguments = ReadBool(reader, AppInsightsSettingKeys.CaptureArguments, defaultValue: false),
            CaptureExceptionMessages = ReadBool(reader, AppInsightsSettingKeys.CaptureExceptionMessages, defaultValue: false),
            LegacyEvents = ReadBool(reader, AppInsightsSettingKeys.LegacyEvents, defaultValue: false),
            UseVersionedDimensions = ReadBool(reader, AppInsightsSettingKeys.UseVersionedDimensions, defaultValue: false),
        };

        if (reader.TryGetValue(AppInsightsSettingKeys.EventName, out string eventName) && !string.IsNullOrWhiteSpace(eventName))
        {
            settings.EventName = eventName;
        }

        if (reader.TryGetValue(AppInsightsSettingKeys.FlushTimeoutSeconds, out int seconds) ||
            (reader.TryGetValue(AppInsightsSettingKeys.FlushTimeoutSeconds, out string text) &&
             int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds)))
        {
            settings.FlushTimeoutSeconds = seconds;
        }

        return settings;
    }

    private static bool ReadBool(IActivitiesSettingsReader reader, string key, bool defaultValue)
    {
        if (reader.TryGetValue(key, out bool b))
        {
            return b;
        }
        return reader.TryGetValue(key, out string s) && bool.TryParse(s, out var parsed) ? parsed : defaultValue;
    }
}
