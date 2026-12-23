using Super.Extensions;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Siem.Activities;

/// <summary>Registers the project's own security event settings in Studio Project Settings.</summary>
public sealed class SiemDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Adds the activity map and the business properties. The machine's operator owns every other setting.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = SiemSettingKeys.Category,
            Header = "Super Security Events",
            Description = "What this project records after the machine's operator has enabled security events."
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SiemSettingKeys.ActivityMap,
            Label = "Activity map",
            Description = "JSON object of full activity type names and security events, such as http.request, or asset:Name. " +
                "Use off to ignore a type. Blank keeps the default map.",
            DefaultValue = string.Empty,
            Validate = SecurityActivityMap.Validate
        });
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = SiemSettingKeys.Properties,
            Label = "Business properties",
            Description = "Up to 16 comma-separated names that Send Security Event may record. Blank records no properties.",
            DefaultValue = string.Empty,
            Validate = SecuritySettings.ValidateProperties
        });
    }
}
