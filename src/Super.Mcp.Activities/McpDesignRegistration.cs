using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Mcp.Activities;

/// <summary>Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds an "MCP" category to Project Settings.</summary>
public sealed class McpDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Registers the MCP project settings in Studio.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = McpSettingKeys.Category,
            Header = "MCP",
            Description = "Model Context Protocol servers that workflows may use.",
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = McpSettingKeys.AllowedServers,
            Label = "Allowed servers and tools",
            Description = "JSON with the servers and the tools of each that workflows may use, or asset:Name. Blank allows none. " +
                "Example: {\"servers\":[{\"url\":\"https://mcp.example.com/mcp\",\"tools\":[\"search_orders\"]}]}",
            DefaultValue = string.Empty,
            Validate = McpPolicy.Validate,
        });
    }
}
