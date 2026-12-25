using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Testing.Activities;

/// <summary>Registers the snapshot settings in Studio Project Settings.</summary>
public sealed class TestingDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Adds the folder and the update mode. The test profile is a setting of Super Extensions.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = TestingSettingKeys.Category,
            Header = "Super Testing",
            Description = "Golden files of Verify Snapshot. The Test profile setting is in the Super Extensions category."
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = TestingSettingKeys.SnapshotFolder,
            Label = "Snapshot folder",
            Description = "Folder of the golden files, below the project folder.",
            DefaultValue = SnapshotFile.DefaultFolder,
            Validate = SnapshotFile.ValidateFolder
        });
        settings.AddSetting(category, new SingleValueEditorDescription<bool>
        {
            Key = TestingSettingKeys.UpdateSnapshots,
            Label = "Update snapshots",
            Description = "Verify Snapshot writes a new or changed golden file instead of reporting the difference. Works only in runs " +
                "that Studio starts. Turn it off after the update and review the files.",
            DefaultValue = false
        });
    }
}
