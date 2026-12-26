using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.CodingAgents.Activities;

/// <summary>Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds a "Coding agents" category to Project Settings.</summary>
public sealed class CodingAgentDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Registers the coding agent project settings in Studio.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = CodingAgentSettingKeys.Category,
            Header = "Coding agents",
            Description = "What coding agents such as Claude Code and Codex may do in workflows.",
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = CodingAgentSettingKeys.MaxAccess,
            Label = "Most access",
            Description = "Off, ReadOnly or EditFiles, or asset:Name. A scope that asks for more fails before the agent starts. Blank means ReadOnly.",
            DefaultValue = string.Empty,
            Validate = AccessPolicy.Validate,
        });
    }
}
