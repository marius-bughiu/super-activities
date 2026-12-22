using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.AppInsights.Activities;

/// <summary>
/// Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds an "App Insights" category
/// to Project Settings with separate debug and runtime connection strings.
/// </summary>
public sealed class AppInsightsDesignRegistration : IRegisterWorkflowDesignApi
{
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
            Description = "Copy the connection string from the resource Overview in the Azure portal. A bare instrumentation key uses the legacy global endpoint.",
            DefaultValue = string.Empty,
            Validate = value => string.IsNullOrWhiteSpace(value) ? string.Empty : AppInsightsConnection.Parse(value).Error ?? string.Empty,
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
            Description = "Include filtered arguments in activity events. Other extensions can also see these values. Free text can contain sensitive data.",
            DefaultValue = false,
        });

        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = AppInsightsSettingKeys.EventName,
            Label = "Event name",
            Description = "Name of the custom event emitted per activity.",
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
