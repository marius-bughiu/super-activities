using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.AppInsights.Activities;

/// <summary>
/// Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds an "App Insights" category
/// to Project Settings with separate debug and runtime connection strings.
/// </summary>
public sealed class AppInsightsDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Registers the Application Insights project settings in Studio.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = AppInsightsSettingKeys.Category,
            Header = "App Insights",
            Description = "Application Insights telemetry for activities.",
        };
        settings.AddCategory(category);

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.InstrumentationKey,
            Label = "Connection string",
            Description = "Use an asset:Name reference or the connection string from the Azure resource Overview. Leave blank for a deployment override. A bare key uses the legacy global endpoint.",
            DefaultValue = string.Empty,
            Validate = value =>
            {
                if (string.IsNullOrWhiteSpace(value)) return string.Empty;
                var text = value.Trim();
                if (text.StartsWith("asset:", StringComparison.OrdinalIgnoreCase))
                    return text.Length == "asset:".Length ? "Enter a nonempty asset name." : string.Empty;
                return AppInsightsConnection.Parse(value).Error ?? string.Empty;
            },
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.Authentication,
            Label = "Authentication",
            Description = "Enter ConnectionString, ManagedIdentity or ServicePrincipal. The last two use Microsoft Entra ID.",
            DefaultValue = "ConnectionString",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.TenantId,
            Label = "Tenant ID",
            Description = "Directory tenant GUID for ServicePrincipal. Supply the secret through SUPER_APPINSIGHTS_CLIENT_SECRET or the Credentials input on Super Initialize.",
            DefaultValue = string.Empty,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.ClientId,
            Label = "Client ID",
            Description = "Application client GUID for ServicePrincipal or a user-assigned managed identity. Leave blank for system-assigned identity.",
            DefaultValue = string.Empty,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.OfflineStorage,
            Label = "Allow offline storage",
            Description = "Allow unsent telemetry to be stored as readable files under the Robot account for retry. Requires persistent local storage.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.Enabled,
            Label = "Enabled",
            Description = "Whether Application Insights telemetry is sent.",
            DefaultValue = true,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.CaptureArguments,
            Label = "Capture arguments",
            Description = "Include filtered arguments in activity telemetry. Other extensions can also see these values. Free text can contain sensitive data.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.CaptureExceptionMessages,
            Label = "Capture exception messages",
            Description = "Add filtered messages to exceptions. Messages can contain sensitive data.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.LegacyEvents,
            Label = "Legacy events",
            Description = "Also send one custom event per activity, as version 1 did. This adds to ingestion cost. Version 3 will remove it.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = AppInsightsSettingKeys.UseVersionedDimensions,
            Label = "Use versioned dimensions",
            Description = "Change the dimension names of custom events and include the job ID when available. Update queries that use the legacy names.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.EventName,
            Label = "Event name",
            Description = "Name of the custom event per activity while Legacy events is on.",
            DefaultValue = "Activity",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<int>
        {
            Key = AppInsightsSettingKeys.FlushTimeoutSeconds,
            Label = "Flush timeout (seconds)",
            Description = "How long the workflow waits for buffered telemetry at completion. Unsent events may be lost when the process exits.",
            DefaultValue = AppInsightsSettings.DefaultFlushTimeoutSeconds,
            Validate = value => AppInsightsSettings.IsValidFlushTimeout(value) ? string.Empty : "Enter 1 to 30 seconds.",
        });
    }
}
