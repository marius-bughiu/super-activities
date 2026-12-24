namespace Super.AppInsights.Activities;

/// <summary>
/// Stable keys for the App Insights project settings. The same keys are used to register the
/// settings at design time and to read their values at runtime.
/// </summary>
public static class AppInsightsSettingKeys
{
    /// <summary>Studio category for Application Insights.</summary>
    public const string Category = "Super.AppInsights";

    /// <summary>
    /// The connection string uses the original 1.0.1 key. UiPath tracks separate debug and runtime
    /// values per key, so this is a single setting; the runtime reader returns the value for the
    /// current execution mode.
    /// </summary>
    public const string InstrumentationKey = "Super.AppInsights.InstrumentationKey";

    /// <summary>Authentication mode used by the exporter.</summary>
    public const string Authentication = "Super.AppInsights.Authentication";
    /// <summary>Microsoft Entra tenant ID for service principal authentication.</summary>
    public const string TenantId = "Super.AppInsights.TenantId";
    /// <summary>Client ID for service principal or user-assigned managed identity authentication.</summary>
    public const string ClientId = "Super.AppInsights.ClientId";
    /// <summary>Whether the exporter may retain unsent data for retry on disk.</summary>
    public const string OfflineStorage = "Super.AppInsights.OfflineStorage";

    /// <summary>Whether to include each activity's argument values in its telemetry.</summary>
    public const string CaptureArguments = "Super.AppInsights.CaptureArguments";

    /// <summary>Whether exceptions include their filtered message.</summary>
    public const string CaptureExceptionMessages = "Super.AppInsights.CaptureExceptionMessages";

    /// <summary>Whether to send one custom event per activity in addition to requests, dependencies and exceptions.</summary>
    public const string LegacyEvents = "Super.AppInsights.LegacyEvents";

    /// <summary>Whether to use versioned dimension names and include the job ID when available.</summary>
    public const string UseVersionedDimensions = "Super.AppInsights.UseVersionedDimensions";

    /// <summary>Whether telemetry is sent at all. Defaults to <c>true</c>.</summary>
    public const string Enabled = "Super.AppInsights.Enabled";

    /// <summary>Name of the custom event per activity while legacy events are on. Defaults to "Activity".</summary>
    public const string EventName = "Super.AppInsights.EventName";

    /// <summary>Maximum time in seconds to wait for buffered telemetry at workflow completion.</summary>
    public const string FlushTimeoutSeconds = "Super.AppInsights.FlushTimeoutSeconds";
}
