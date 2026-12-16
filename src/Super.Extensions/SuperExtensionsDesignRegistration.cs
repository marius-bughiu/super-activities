using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Extensions;

/// <summary>
/// Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds a "Super Extensions" category
/// to Project Settings.
/// </summary>
public sealed class SuperExtensionsDesignRegistration : IRegisterWorkflowDesignApi
{
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = SuperExtensionsSettingKeys.Category,
            Header = "Super Extensions",
            Description = "How Super Initialize runs the installed extensions.",
        };
        settings.AddCategory(category);

        settings.AddSetting(category, new SingleValueEditorDescription<int>
        {
            Key = SuperExtensionsSettingKeys.FailureThreshold,
            Label = "Extension failure threshold",
            Description = "An extension whose check or callback fails this many times in a row is disabled for the rest of the run. Extension failures never stop the workflow.",
            DefaultValue = ExtensionFailureTracker.DefaultThreshold,
            Validate = value => value >= 1 ? string.Empty : "Enter 1 or more.",
        });

        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = SuperExtensionsSettingKeys.FailJobOnAttachFailure,
            Label = "Fail the job if Super can't attach",
            Description = "Off: the workflow runs without extensions and Super logs one warning. On: Super Initialize throws, so the job fails unless a Try Catch handles it.",
            DefaultValue = false,
        });
    }
}
