using Super.Config.Activities.Flags;
using Super.Extensions;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Config.Activities;

/// <summary>Registers the source of the feature flags in Studio Project Settings.</summary>
public sealed class ConfigDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Adds the setting with the flag definitions.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = ConfigSettingKeys.Category,
            Header = "Super Feature Flags",
            Description = "Where Get Feature Flag and If Feature Enabled find the flags."
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = ConfigSettingKeys.FeatureFlags,
            Label = "Feature flags",
            Description = "Path of a JSON file with flag definitions, asset:Name or the JSON text. A relative path starts in the project " +
                "directory. The variable SUPER_CONFIG_FEATURE_FLAGS replaces this value for a job or Robot. Blank sets no source, " +
                "so each activity returns its default value.",
            DefaultValue = string.Empty,
            Validate = Validate
        });
    }

    // Studio does not know the folder of the project here, so it checks only JSON text.
    private static string Validate(string? text)
    {
        if (text is null || RedactionSettings.IsAsset(text) || !FlagSource.IsJson(text)) return string.Empty;
        try { FlagSet.Parse(text); return string.Empty; }
        catch (FlagException ex) { return ex.Message; }
    }
}
